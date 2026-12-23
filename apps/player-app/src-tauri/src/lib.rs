use base64::Engine;
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::collections::HashSet;
use std::fs;
use std::io::{Cursor, Read, Write};
use std::path::{Component, Path, PathBuf};
use std::process::Command;
use std::time::{SystemTime, UNIX_EPOCH};
use tauri::menu::{Menu, MenuItem};
use tauri::tray::{MouseButton, MouseButtonState, TrayIconBuilder, TrayIconEvent};
use tauri::{AppHandle, Manager, WindowEvent};
use zip::write::SimpleFileOptions;
use zip::{CompressionMethod, ZipArchive, ZipWriter};

const MAX_ZIP_BYTES: u64 = 256 * 1024 * 1024;
const MAX_EXTRACTED_BYTES: u64 = 512 * 1024 * 1024;
const MAX_ENTRIES: usize = 5000;
const WIREGUARD_MSI: &[u8] = include_bytes!("../resources/wireguard-amd64-1.1.1.msi");

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
struct LocalWorld {
    name: String,
    world_id: String,
    account_id: String,
    path: String,
    storage: String,
    has_caves: bool,
    size_bytes: u64,
    modified_at: u64,
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
struct PreparedWorldUpload {
    file_name: String,
    base64: String,
    size_bytes: u64,
    world_name: String,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct WgStatus {
    installed: bool,
    exe_path: String,
    config_path: String,
    config_exists: bool,
    tunnel_running: bool,
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
struct ImportedMod {
    name: String,
    sha256: String,
    size_bytes: u64,
    path: String,
    files: usize,
}

fn hide_window(cmd: &mut Command) {
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        const CREATE_NO_WINDOW: u32 = 0x0800_0000;
        cmd.creation_flags(CREATE_NO_WINDOW);
    }
}

fn sha256_hex(bytes: &[u8]) -> String {
    let digest = Sha256::digest(bytes);
    let mut out = String::with_capacity(64);
    for b in digest {
        use std::fmt::Write as _;
        let _ = write!(&mut out, "{b:02x}");
    }
    out
}

fn valid_mod_name(name: &str) -> bool {
    let mut chars = name.chars();
    match chars.next() {
        Some(c) if c.is_ascii_alphanumeric() => {}
        _ => return false,
    }
    name.len() <= 64
        && !name.contains("..")
        && chars.all(|c| c.is_ascii_alphanumeric() || matches!(c, '_' | '.' | '-'))
}

fn sanitize_mod_name(suggested: &str) -> Result<String, String> {
    let base = Path::new(suggested)
        .file_stem()
        .map(|s| s.to_string_lossy().to_string())
        .unwrap_or_default();
    if !valid_mod_name(&base) {
        return Err(format!("Invalid mod name '{suggested}'."));
    }
    Ok(base)
}

fn same_path(a: &Path, b: &Path) -> bool {
    a.to_string_lossy().eq_ignore_ascii_case(&b.to_string_lossy())
}

fn safe_join(root: &Path, relative: &str) -> Result<PathBuf, String> {
    let rel = Path::new(relative);
    for comp in rel.components() {
        match comp {
            Component::Normal(_) => {}
            _ => return Err("Zip contains an unsafe path.".to_string()),
        }
    }
    Ok(root.join(rel))
}

fn local_app_data() -> PathBuf {
    if let Ok(v) = std::env::var("LOCALAPPDATA") {
        if !v.trim().is_empty() {
            return PathBuf::from(v);
        }
    }
    if let Ok(v) = std::env::var("USERPROFILE") {
        return PathBuf::from(v).join("AppData").join("Local");
    }
    PathBuf::from(".")
}

fn wg_dir() -> PathBuf {
    local_app_data().join("DSTHosting")
}

fn wg_config_path() -> PathBuf {
    wg_dir().join("dsthost.conf")
}

fn wireguard_exe() -> Option<PathBuf> {
    let candidates = [
        r"C:\Program Files\WireGuard\wireguard.exe",
        r"C:\Program Files (x86)\WireGuard\wireguard.exe",
    ];
    candidates
        .iter()
        .map(PathBuf::from)
        .find(|p| p.exists())
}

fn ps_quote(value: &str) -> String {
    format!("'{}'", value.replace('\'', "''"))
}

fn extract_vdf_paths(vdf: &str) -> Vec<PathBuf> {
    let mut out = Vec::new();
    for line in vdf.lines() {
        if !line.contains("\"path\"") {
            continue;
        }
        let mut parts: Vec<&str> = line.split('"').filter(|s| !s.trim().is_empty()).collect();
        if parts.len() >= 4 {
            let raw = parts.remove(3);
            let normalized = raw.replace("\\\\", "\\");
            out.push(PathBuf::from(normalized));
        }
    }
    out
}

fn steam_libraries() -> Vec<PathBuf> {
    let mut roots: Vec<PathBuf> = Vec::new();
    let mut cmd = Command::new("reg");
    cmd.args(["query", r"HKCU\Software\Valve\Steam", "/v", "SteamPath"]);
    hide_window(&mut cmd);
    if let Ok(output) = cmd.output() {
        let text = String::from_utf8_lossy(&output.stdout);
        for line in text.lines() {
            if let Some(idx) = line.find("REG_SZ") {
                let path = line[idx + 6..].trim().replace('/', "\\");
                if !path.is_empty() {
                    roots.push(PathBuf::from(path));
                }
            }
        }
    }
    let defaults = [
        r"C:\Program Files (x86)\Steam",
        r"C:\Program Files\Steam",
    ];
    for d in defaults {
        let p = PathBuf::from(d);
        if p.exists() && !roots.iter().any(|r| same_path(r, &p)) {
            roots.push(p);
        }
    }
    let mut libraries = roots.clone();
    for root in &roots {
        if let Ok(vdf) = fs::read_to_string(root.join("steamapps").join("libraryfolders.vdf")) {
            for lib in extract_vdf_paths(&vdf) {
                if !libraries.iter().any(|l| same_path(l, &lib)) {
                    libraries.push(lib);
                }
            }
        }
    }
    for drive in b'C'..=b'Z' {
        let letter = drive as char;
        for sub in ["SteamLibrary", "Steam"] {
            let p = PathBuf::from(format!("{letter}:\\{sub}"));
            if p.join("steamapps").exists() && !libraries.iter().any(|l| same_path(l, &p)) {
                libraries.push(p);
            }
        }
    }
    libraries
}

#[tauri::command]
fn detect_mods_folder() -> String {
    let mut libraries = steam_libraries();
    for lib in &libraries {
        let game = lib.join("steamapps").join("common").join("Don't Starve Together");
        if game.exists() {
            return game.join("mods").to_string_lossy().to_string();
        }
    }
    if let Ok(profile) = std::env::var("USERPROFILE") {
        let docs_mods = PathBuf::from(profile).join("Documents").join("Klei").join("DoNotStarveTogether").join("mods");
        if docs_mods.exists() {
            return docs_mods.to_string_lossy().to_string();
        }
    }
    if libraries.is_empty() {
        libraries.push(PathBuf::from(r"C:\Program Files (x86)\Steam"));
    }
    libraries[0]
        .join("steamapps")
        .join("common")
        .join("Don't Starve Together")
        .join("mods")
        .to_string_lossy()
        .to_string()
}

fn file_name_string(path: &Path) -> String {
    path.file_name()
        .map(|name| name.to_string_lossy().to_string())
        .unwrap_or_default()
}

fn dir_has_entries(path: &Path) -> bool {
    fs::read_dir(path)
        .map(|mut entries| entries.next().is_some())
        .unwrap_or(false)
}

fn is_valid_world_dir(path: &Path) -> bool {
    if !path.join("cluster.ini").is_file() {
        return false;
    }
    path.join("Master.zip").is_file() || dir_has_entries(&path.join("Master").join("save"))
}

fn world_has_caves(path: &Path) -> bool {
    path.join("Caves.zip").is_file() || dir_has_entries(&path.join("Caves").join("save"))
}

fn ini_get(text: &str, wanted_section: &str, wanted_key: &str) -> Option<String> {
    let mut section = String::new();
    for raw in text.lines() {
        let line = raw.trim();
        if line.is_empty() || line.starts_with(';') || line.starts_with('#') {
            continue;
        }
        if line.starts_with('[') && line.ends_with(']') {
            section = line[1..line.len() - 1].trim().to_string();
            continue;
        }
        if !section.eq_ignore_ascii_case(wanted_section) {
            continue;
        }
        let Some(eq) = line.find('=') else { continue };
        if !line[..eq].trim().eq_ignore_ascii_case(wanted_key) {
            continue;
        }
        let mut value = line[eq + 1..].trim().to_string();
        if value.len() >= 2
            && ((value.starts_with('"') && value.ends_with('"'))
                || (value.starts_with('\'') && value.ends_with('\'')))
        {
            value = value[1..value.len() - 1].to_string();
        }
        return Some(value);
    }
    None
}

fn clean_world_name(raw: &str) -> Option<String> {
    let cleaned: String = raw
        .chars()
        .filter(|c| !c.is_control())
        .collect::<String>()
        .trim()
        .chars()
        .take(80)
        .collect();
    let cleaned = cleaned.trim().to_string();
    if cleaned.is_empty() {
        None
    } else {
        Some(cleaned)
    }
}

fn world_display_name(world: &Path) -> String {
    let ini = fs::read_to_string(world.join("cluster.ini")).unwrap_or_default();
    if let Some(raw) = ini_get(&ini, "NETWORK", "cluster_name") {
        if let Some(cleaned) = clean_world_name(&raw) {
            return cleaned;
        }
    }
    let folder = file_name_string(world);
    clean_world_name(&folder).unwrap_or_else(|| "Imported World".to_string())
}

fn accumulate_world_file(path: &Path, stats: &mut (u64, u64)) {
    let Ok(meta) = fs::metadata(path) else { return };
    if !meta.is_file() {
        return;
    }
    stats.0 = stats.0.saturating_add(meta.len());
    if let Ok(modified) = meta.modified() {
        if let Ok(duration) = modified.duration_since(UNIX_EPOCH) {
            stats.1 = stats.1.max(duration.as_secs());
        }
    }
}

fn accumulate_world_dir(dir: &Path, stats: &mut (u64, u64)) {
    let mut stack = vec![dir.to_path_buf()];
    while let Some(current) = stack.pop() {
        let Ok(entries) = fs::read_dir(&current) else { continue };
        for entry in entries.flatten() {
            let Ok(file_type) = entry.file_type() else { continue };
            let path = entry.path();
            if file_type.is_dir() {
                stack.push(path);
            } else if file_type.is_file() {
                accumulate_world_file(&path, stats);
            }
        }
    }
}

fn world_stats(world: &Path) -> (u64, u64) {
    let mut stats = (0u64, 0u64);
    accumulate_world_file(&world.join("cluster.ini"), &mut stats);
    for shard in ["Master", "Caves"] {
        let zip_path = world.join(format!("{shard}.zip"));
        if zip_path.is_file() {
            accumulate_world_file(&zip_path, &mut stats);
            continue;
        }
        let shard_dir = world.join(shard);
        accumulate_world_dir(&shard_dir.join("save"), &mut stats);
        for meta in ["leveldataoverride.lua", "worldgenoverride.lua", "modoverrides.lua"] {
            accumulate_world_file(&shard_dir.join(meta), &mut stats);
        }
    }
    stats
}

fn account_id_for(world: &Path, root: &Path) -> String {
    let parts: Vec<String> = world
        .strip_prefix(root)
        .ok()
        .map(|rel| {
            rel.components()
                .filter_map(|c| match c {
                    Component::Normal(value) => Some(value.to_string_lossy().to_string()),
                    _ => None,
                })
                .collect()
        })
        .unwrap_or_default();
    match parts.as_slice() {
        [account, cloud, _] if cloud.eq_ignore_ascii_case("CloudSaves") => account.clone(),
        [account, _] => account.clone(),
        _ => "Local".to_string(),
    }
}

fn add_local_world(
    world: &Path,
    root: &Path,
    storage: &str,
    out: &mut Vec<LocalWorld>,
    seen: &mut HashSet<String>,
) {
    let key = world.to_string_lossy().replace('/', "\\").to_ascii_lowercase();
    if !seen.insert(key) {
        return;
    }
    let (size_bytes, modified_at) = world_stats(world);
    out.push(LocalWorld {
        name: world_display_name(world),
        world_id: file_name_string(world),
        account_id: account_id_for(world, root),
        path: world.to_string_lossy().to_string(),
        storage: storage.to_string(),
        has_caves: world_has_caves(world),
        size_bytes,
        modified_at,
    });
}

fn collect_cloud_saves(
    cloud_dir: &Path,
    root: &Path,
    out: &mut Vec<LocalWorld>,
    seen: &mut HashSet<String>,
) {
    let Ok(entries) = fs::read_dir(cloud_dir) else { return };
    for entry in entries.flatten() {
        let path = entry.path();
        if path.is_dir() && is_valid_world_dir(&path) {
            add_local_world(&path, root, "Cloud save", out, seen);
        }
    }
}

fn collect_cluster_children(
    dir: &Path,
    root: &Path,
    storage: &str,
    out: &mut Vec<LocalWorld>,
    seen: &mut HashSet<String>,
) {
    let Ok(entries) = fs::read_dir(dir) else { return };
    for entry in entries.flatten() {
        let path = entry.path();
        if path.is_dir() && is_valid_world_dir(&path) {
            add_local_world(&path, root, storage, out, seen);
        }
    }
}

fn collect_worlds_in(root: &Path, out: &mut Vec<LocalWorld>, seen: &mut HashSet<String>) {
    let Ok(entries) = fs::read_dir(root) else { return };
    for entry in entries.flatten() {
        let path = entry.path();
        if !path.is_dir() {
            continue;
        }
        let folder = file_name_string(&path);
        if folder.eq_ignore_ascii_case("CloudSaves") {
            collect_cloud_saves(&path, root, out, seen);
            continue;
        }
        if folder.eq_ignore_ascii_case("backup")
            || folder.eq_ignore_ascii_case("client_save")
            || folder.eq_ignore_ascii_case("cached_mod_manifests")
            || folder.eq_ignore_ascii_case("motd_cache")
            || folder.eq_ignore_ascii_case("trash")
        {
            continue;
        }
        if is_valid_world_dir(&path) {
            add_local_world(&path, root, "Local cluster", out, seen);
            continue;
        }
        if folder.eq_ignore_ascii_case("MyDedicatedServer") {
            collect_cluster_children(&path, root, "Local dedicated", out, seen);
            continue;
        }
        // Player account folder: CloudSaves plus local Cluster_* worlds.
        let Ok(children) = fs::read_dir(&path) else { continue };
        for child in children.flatten() {
            let child_path = child.path();
            if !child_path.is_dir() {
                continue;
            }
            let child_name = file_name_string(&child_path);
            if child_name.eq_ignore_ascii_case("CloudSaves") {
                collect_cloud_saves(&child_path, root, out, seen);
            } else if child_name.eq_ignore_ascii_case("MyDedicatedServer") {
                collect_cluster_children(&child_path, root, "Local dedicated", out, seen);
            } else if !child_name.eq_ignore_ascii_case("client_save")
                && is_valid_world_dir(&child_path)
            {
                add_local_world(&child_path, root, "Local cluster", out, seen);
            }
        }
    }
}

fn sort_local_worlds(worlds: &mut [LocalWorld]) {
    worlds.sort_by(|a, b| {
        b.modified_at
            .cmp(&a.modified_at)
            .then_with(|| a.name.to_lowercase().cmp(&b.name.to_lowercase()))
    });
}

#[cfg(test)]
fn scan_worlds_in(root: &Path) -> Vec<LocalWorld> {
    let mut worlds = Vec::new();
    let mut seen = HashSet::new();
    collect_worlds_in(root, &mut worlds, &mut seen);
    sort_local_worlds(&mut worlds);
    worlds
}

fn dst_data_roots() -> Vec<PathBuf> {
    let mut candidates = Vec::new();
    if let Ok(profile) = std::env::var("USERPROFILE") {
        candidates.push(PathBuf::from(profile).join("Documents").join("Klei").join("DoNotStarveTogether"));
    }
    for key in ["OneDrive", "OneDriveConsumer", "OneDriveCommercial"] {
        if let Ok(onedrive) = std::env::var(key) {
            candidates.push(PathBuf::from(onedrive).join("Documents").join("Klei").join("DoNotStarveTogether"));
        }
    }
    let mut seen = HashSet::new();
    candidates
        .into_iter()
        .filter(|path| {
            path.is_dir()
                && seen.insert(path.to_string_lossy().replace('/', "\\").to_ascii_lowercase())
        })
        .collect()
}

#[tauri::command]
fn scan_local_worlds() -> Result<Vec<LocalWorld>, String> {
    let roots = dst_data_roots();
    if roots.is_empty() {
        return Err(
            "No Don't Starve Together folder was found at Documents\\Klei\\DoNotStarveTogether."
                .to_string(),
        );
    }
    let mut worlds = Vec::new();
    let mut seen = HashSet::new();
    for root in roots {
        collect_worlds_in(&root, &mut worlds, &mut seen);
    }
    sort_local_worlds(&mut worlds);
    Ok(worlds)
}

fn allowed_world_path(path: &Path) -> Result<PathBuf, String> {
    let canonical = fs::canonicalize(path).map_err(|e| format!("Cannot read world folder: {e}"))?;
    if !is_valid_world_dir(&canonical) {
        return Err(
            "That folder is not a DST world (expected cluster.ini plus Master.zip or Master/save)."
                .to_string(),
        );
    }
    let roots = dst_data_roots();
    let target = canonical.to_string_lossy().replace('/', "\\").to_ascii_lowercase();
    for root in roots {
        let root_canon = fs::canonicalize(&root).unwrap_or(root);
        let root_text = root_canon
            .to_string_lossy()
            .replace('/', "\\")
            .trim_end_matches('\\')
            .to_ascii_lowercase();
        if target == root_text || target.starts_with(&format!("{root_text}\\")) {
            return Ok(canonical);
        }
    }
    Err("Only worlds under Documents\\Klei\\DoNotStarveTogether can be uploaded.".to_string())
}

fn sanitize_world_file_name(name: &str) -> String {
    let mut out = String::new();
    for ch in name.chars() {
        if out.len() >= 48 {
            break;
        }
        if ch.is_ascii_alphanumeric() || matches!(ch, '_' | '.' | '-') {
            out.push(ch);
        } else if !out.is_empty() && !out.ends_with('-') {
            out.push('-');
        }
    }
    let trimmed = out.trim_matches(|c| c == '.' || c == '-' || c == '_');
    if trimmed.is_empty() {
        "world".to_string()
    } else {
        trimmed.chars().take(48).collect()
    }
}

fn add_zip_file(
    writer: &mut ZipWriter<Cursor<Vec<u8>>>,
    source: &Path,
    entry_name: &str,
    options: SimpleFileOptions,
) -> Result<(), String> {
    writer
        .start_file(entry_name, options)
        .map_err(|e| format!("Cannot add {entry_name} to world zip: {e}"))?;
    let mut input =
        fs::File::open(source).map_err(|e| format!("Cannot read {}: {e}", source.display()))?;
    let mut buffer = [0u8; 65536];
    loop {
        let read = input
            .read(&mut buffer)
            .map_err(|e| format!("Cannot read {}: {e}", source.display()))?;
        if read == 0 {
            break;
        }
        writer
            .write_all(&buffer[..read])
            .map_err(|e| format!("Cannot write {entry_name} to world zip: {e}"))?;
    }
    Ok(())
}

fn add_zip_dir(
    writer: &mut ZipWriter<Cursor<Vec<u8>>>,
    source_dir: &Path,
    zip_prefix: &str,
    options: SimpleFileOptions,
) -> Result<(), String> {
    if !source_dir.is_dir() {
        return Ok(());
    }
    let mut stack = vec![(source_dir.to_path_buf(), zip_prefix.trim_end_matches('/').to_string())];
    while let Some((dir, prefix)) = stack.pop() {
        let entries = fs::read_dir(&dir)
            .map_err(|e| format!("Cannot read {}: {e}", dir.display()))?;
        let mut items: Vec<(String, PathBuf, fs::FileType)> = Vec::new();
        for entry in entries.flatten() {
            let Ok(file_type) = entry.file_type() else { continue };
            items.push((
                entry.file_name().to_string_lossy().to_string(),
                entry.path(),
                file_type,
            ));
        }
        items.sort_by(|a, b| a.0.to_lowercase().cmp(&b.0.to_lowercase()));
        for (name, path, file_type) in items {
            let entry_name = format!("{prefix}/{}", name.replace('\\', "/"));
            if file_type.is_dir() {
                stack.push((path, entry_name));
            } else if file_type.is_file() {
                add_zip_file(writer, &path, &entry_name, options)?;
            }
        }
    }
    Ok(())
}

fn add_world_shard(
    writer: &mut ZipWriter<Cursor<Vec<u8>>>,
    world: &Path,
    shard: &str,
    deflated: SimpleFileOptions,
    stored: SimpleFileOptions,
) -> Result<bool, String> {
    let zip_path = world.join(format!("{shard}.zip"));
    if zip_path.is_file() {
        add_zip_file(writer, &zip_path, &format!("{shard}.zip"), stored)?;
        return Ok(true);
    }
    let shard_dir = world.join(shard);
    let save_dir = shard_dir.join("save");
    if !dir_has_entries(&save_dir) {
        return Ok(false);
    }
    add_zip_dir(writer, &save_dir, &format!("{shard}/save"), deflated)?;
    for meta in ["leveldataoverride.lua", "worldgenoverride.lua", "modoverrides.lua"] {
        let path = shard_dir.join(meta);
        if path.is_file() {
            add_zip_file(writer, &path, &format!("{shard}/{meta}"), deflated)?;
        }
    }
    Ok(true)
}

fn prepare_world_upload(world: &Path) -> Result<PreparedWorldUpload, String> {
    if !is_valid_world_dir(world) {
        return Err(
            "This folder is not a DST world (expected cluster.ini plus Master.zip or Master/save)."
                .to_string(),
        );
    }
    let world_name = world_display_name(world);
    let file_name = format!("{}.zip", sanitize_world_file_name(&world_name));
    let deflated = SimpleFileOptions::default().compression_method(CompressionMethod::Deflated);
    let stored = SimpleFileOptions::default().compression_method(CompressionMethod::Stored);

    let mut writer = ZipWriter::new(Cursor::new(Vec::new()));
    add_zip_file(
        &mut writer,
        &world.join("cluster.ini"),
        "cluster.ini",
        deflated,
    )?;
    if !add_world_shard(&mut writer, world, "Master", deflated, stored)? {
        return Err("This world folder has no Master.zip or Master/save to upload.".to_string());
    }
    let _ = add_world_shard(&mut writer, world, "Caves", deflated, stored)?;
    let cursor = writer
        .finish()
        .map_err(|e| format!("Cannot finish world zip: {e}"))?;
    let bytes = cursor.into_inner();
    if bytes.is_empty() {
        return Err("Prepared world zip is empty.".to_string());
    }
    if bytes.len() as u64 > MAX_ZIP_BYTES {
        return Err("World zip is larger than 256 MB. Upload a smaller save or clean old logs/snapshots.".to_string());
    }
    let size_bytes = bytes.len() as u64;
    let base64 = base64::engine::general_purpose::STANDARD.encode(&bytes);
    Ok(PreparedWorldUpload {
        file_name,
        base64,
        size_bytes,
        world_name,
    })
}

#[tauri::command]
fn prepare_world_zip_base64(path: String) -> Result<PreparedWorldUpload, String> {
    let raw = PathBuf::from(path.trim());
    let canonical = allowed_world_path(&raw)?;
    prepare_world_upload(&canonical)
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct RequiredMod {
    name: String,
    #[serde(default)]
    sha256: String,
    #[serde(default)]
    version: String,
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
struct ModCheckResult {
    name: String,
    installed: bool,
    needs_update: bool,
    local_version: String,
}

fn extract_modinfo_string(text: &str, key: &str) -> Option<String> {
    for line in text.lines() {
        let trimmed = line.trim_start();
        let Some(rest) = trimmed.strip_prefix(key) else { continue };
        if !(rest.starts_with('=') || rest.starts_with(' ') || rest.starts_with('\t')) {
            continue;
        }
        let Some(eq) = rest.find('=') else { continue };
        let value = rest[eq + 1..].trim_start();
        let mut chars = value.chars();
        let Some(quote) = chars.next() else { continue };
        if quote != '"' && quote != '\'' {
            continue;
        }
        let mut out = String::new();
        let mut escaped = false;
        for ch in chars {
            if escaped {
                out.push(ch);
                escaped = false;
            } else if ch == '\\' {
                escaped = true;
            } else if ch == quote {
                break;
            } else {
                out.push(ch);
            }
        }
        if !out.is_empty() {
            return Some(out);
        }
    }
    None
}

#[tauri::command]
fn check_installed_mods(mods_root: String, mods: Vec<RequiredMod>) -> Vec<ModCheckResult> {
    let root = PathBuf::from(mods_root.trim());
    if !root.is_dir() || mods.is_empty() {
        return Vec::new();
    }
    let mut dirs: Vec<(String, PathBuf)> = Vec::new();
    if let Ok(entries) = fs::read_dir(&root) {
        for entry in entries.flatten() {
            let p = entry.path();
            if p.is_dir() && p.join("modinfo.lua").exists() {
                if let Some(name) = p.file_name() {
                    dirs.push((name.to_string_lossy().to_string(), p));
                }
            }
        }
    }
    mods.into_iter().map(|wanted| {
        let found = dirs.iter().find(|(dir, _)| dir.eq_ignore_ascii_case(&wanted.name));
        let Some((_, dir)) = found else {
            return ModCheckResult { name: wanted.name, installed: false, needs_update: false, local_version: String::new() };
        };
        let modinfo = fs::read_to_string(dir.join("modinfo.lua")).unwrap_or_default();
        let local_version = extract_modinfo_string(&modinfo, "version").unwrap_or_default();
        let marker = fs::read_to_string(dir.join(".dsthost-mod")).unwrap_or_default();
        let marker = marker.trim().to_string();
        let needs_update = if !marker.is_empty() && !wanted.sha256.trim().is_empty() {
            !marker.eq_ignore_ascii_case(wanted.sha256.trim())
        } else {
            let lv = local_version.trim().to_ascii_lowercase();
            let sv = wanted.version.trim().to_ascii_lowercase();
            !sv.is_empty() && lv != sv
        };
        ModCheckResult { name: wanted.name, installed: true, needs_update, local_version }
    }).collect()
}

#[tauri::command]
fn install_mod_zip(zip_base64: String, mod_name: String, expected_sha256: String, mods_root: String) -> Result<ImportedMod, String> {
    let bytes = base64::engine::general_purpose::STANDARD
        .decode(zip_base64.as_bytes())
        .map_err(|e| format!("Invalid mod payload: {e}"))?;
    if bytes.is_empty() {
        return Err("Mod zip is empty.".to_string());
    }
    if bytes.len() as u64 > MAX_ZIP_BYTES {
        return Err("Mod zip is larger than 256 MB.".to_string());
    }
    let sha256 = sha256_hex(&bytes);
    if !expected_sha256.trim().is_empty() && !sha256.eq_ignore_ascii_case(expected_sha256.trim()) {
        return Err(format!("SHA-256 mismatch for {mod_name}: expected {expected_sha256}, got {sha256}"));
    }
    let root = PathBuf::from(mods_root.trim());
    if mods_root.trim().is_empty() {
        return Err("Select the DST mods folder first.".to_string());
    }
    fs::create_dir_all(&root).map_err(|e| format!("Cannot create mods folder: {e}"))?;

    let mut archive = ZipArchive::new(Cursor::new(bytes.as_slice())).map_err(|e| format!("Invalid zip: {e}"))?;
    if archive.len() > MAX_ENTRIES {
        return Err("Mod zip has too many files.".to_string());
    }

    struct EntryMeta {
        name: String,
        is_dir: bool,
    }
    let mut metas: Vec<EntryMeta> = Vec::with_capacity(archive.len());
    let mut modinfo_index: Option<usize> = None;
    for i in 0..archive.len() {
        let entry = archive.by_index(i).map_err(|e| format!("Invalid zip entry: {e}"))?;
        let raw = entry.name().replace('\\', "/");
        if raw.starts_with('/') || raw.contains("..") {
            return Err("Zip contains an unsafe path.".to_string());
        }
        if let Some(mode) = entry.unix_mode() {
            if mode & 0o170000 == 0o120000 {
                return Err("Zip contains a symlink.".to_string());
            }
        }
        let lower = raw.to_ascii_lowercase();
        if modinfo_index.is_none() && lower.ends_with("modinfo.lua") {
            modinfo_index = Some(i);
        }
        metas.push(EntryMeta { name: raw, is_dir: entry.is_dir() });
    }
    let modinfo_index = modinfo_index.ok_or_else(|| "Mod zip does not contain modinfo.lua.".to_string())?;

    let modinfo_path = metas[modinfo_index].name.trim_start_matches('/');
    let prefix = match modinfo_path.rfind('/') {
        Some(idx) => modinfo_path[..=idx].to_string(),
        None => String::new(),
    };
    let name = if prefix.is_empty() {
        sanitize_mod_name(&mod_name)?
    } else {
        let folder = prefix.trim_end_matches('/').rsplit('/').next().unwrap_or("");
        if !valid_mod_name(folder) {
            return Err(format!("Invalid mod folder name '{folder}'."));
        }
        folder.to_string()
    };

    let nonce = SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default().as_nanos();
    let temp_dir = root.join(format!(".extract-{}-{}", std::process::id(), nonce));
    fs::create_dir_all(&temp_dir).map_err(|e| format!("Cannot create temp extract folder: {e}"))?;

    let result = (|| -> Result<(usize, u64), String> {
        let mut extracted_bytes: u64 = 0;
        let mut files = 0usize;
        let prefix_lower = prefix.to_ascii_lowercase();
        for i in 0..archive.len() {
            let meta = &metas[i];
            if meta.is_dir || meta.name.is_empty() {
                continue;
            }
            if !prefix.is_empty() && !meta.name.to_ascii_lowercase().starts_with(&prefix_lower) {
                return Err("Mod zip contains files outside the mod folder.".to_string());
            }
            let relative = if prefix.is_empty() { meta.name.trim_start_matches('/') } else { &meta.name[prefix.len()..] };
            if relative.is_empty() {
                continue;
            }
            let dest = safe_join(&temp_dir, relative)?;
            if let Some(parent) = dest.parent() {
                fs::create_dir_all(parent).map_err(|e| format!("Cannot create mod folder: {e}"))?;
            }
            let mut entry = archive.by_index(i).map_err(|e| format!("Invalid zip entry: {e}"))?;
            if entry.size() > MAX_EXTRACTED_BYTES || extracted_bytes + entry.size() > MAX_EXTRACTED_BYTES {
                return Err("Extracted mod is larger than 512 MB.".to_string());
            }
            let mut out = fs::File::create(&dest).map_err(|e| format!("Cannot write mod file: {e}"))?;
            let mut buffer = [0u8; 65_536];
            loop {
                let n = entry.read(&mut buffer).map_err(|e| format!("Failed reading mod entry: {e}"))?;
                if n == 0 {
                    break;
                }
                extracted_bytes += n as u64;
                if extracted_bytes > MAX_EXTRACTED_BYTES {
                    return Err("Extracted mod is larger than 512 MB.".to_string());
                }
                out.write_all(&buffer[..n]).map_err(|e| format!("Failed writing mod file: {e}"))?;
            }
            files += 1;
        }
        fs::write(temp_dir.join(".dsthost-mod"), format!("{sha256}\n"))
            .map_err(|e| format!("Cannot write mod marker: {e}"))?;
        Ok((files, extracted_bytes))
    })();

    let (files, extracted_bytes) = match result {
        Ok(v) => v,
        Err(e) => {
            let _ = fs::remove_dir_all(&temp_dir);
            return Err(e);
        }
    };

    let final_dir = root.join(&name);
    if final_dir.is_dir() {
        if let Err(e) = fs::remove_dir_all(&final_dir) {
            let _ = fs::remove_dir_all(&temp_dir);
            return Err(format!("Cannot replace existing mod folder: {e}"));
        }
    } else if final_dir.exists() {
        let _ = fs::remove_file(&final_dir);
    }
    if let Err(e) = fs::rename(&temp_dir, &final_dir) {
        let _ = fs::remove_dir_all(&temp_dir);
        return Err(format!("Cannot install mod folder: {e}"));
    }
    let final_zip = root.join(format!("{name}.zip"));
    if let Err(e) = fs::write(&final_zip, &bytes) {
        return Err(format!("Mod extracted, but saving zip copy failed: {e}"));
    }

    Ok(ImportedMod {
        name,
        sha256,
        size_bytes: extracted_bytes,
        path: final_dir.to_string_lossy().to_string(),
        files,
    })
}

#[tauri::command]
fn save_wg_config(content: String) -> Result<String, String> {
    if !content.contains("[Interface]") || !content.contains("[Peer]") {
        return Err("The server returned an invalid WireGuard configuration.".to_string());
    }
    let dir = wg_dir();
    fs::create_dir_all(&dir).map_err(|e| format!("Cannot create config folder: {e}"))?;
    let path = wg_config_path();
    fs::write(&path, content).map_err(|e| format!("Cannot write WireGuard config: {e}"))?;
    Ok(path.to_string_lossy().to_string())
}

#[tauri::command]
fn load_wg_config() -> Option<String> {
    fs::read_to_string(wg_config_path()).ok()
}

#[tauri::command]
fn wg_status() -> WgStatus {
    let exe = wireguard_exe();
    let cfg = wg_config_path();
    let mut running = false;
    let mut cmd = Command::new("sc");
    cmd.args(["query", "WireGuardTunnel$dsthost"]);
    hide_window(&mut cmd);
    if let Ok(out) = cmd.output() {
        let text = String::from_utf8_lossy(&out.stdout);
        running = text.to_uppercase().contains("RUNNING");
    }
    WgStatus {
        installed: exe.is_some(),
        exe_path: exe.map(|p| p.to_string_lossy().to_string()).unwrap_or_default(),
        config_path: cfg.to_string_lossy().to_string(),
        config_exists: cfg.exists(),
        tunnel_running: running,
    }
}

fn run_powershell(script: &str) -> Result<String, String> {
    let mut cmd = Command::new("powershell");
    cmd.args(["-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", script]);
    hide_window(&mut cmd);
    let out = cmd.output().map_err(|e| format!("Failed to run PowerShell: {e}"))?;
    let stdout = String::from_utf8_lossy(&out.stdout).trim().to_string();
    let stderr = String::from_utf8_lossy(&out.stderr).trim().to_string();
    if !out.status.success() {
        return Err(if !stderr.is_empty() { stderr } else if !stdout.is_empty() { stdout } else { format!("PowerShell exited with {}", out.status) });
    }
    Ok(stdout)
}

#[tauri::command]
fn install_wireguard() -> Result<String, String> {
    if wireguard_exe().is_some() {
        return Ok("WireGuard is already installed.".to_string());
    }
    let msi_path = std::env::temp_dir().join("dsthost-wireguard-amd64-1.1.1.msi");
    fs::write(&msi_path, WIREGUARD_MSI).map_err(|e| format!("Cannot write WireGuard installer: {e}"))?;
    let arg = format!("/i \"{}\" /qn /norestart", msi_path.to_string_lossy());
    let script = format!(
        "$p = Start-Process -FilePath 'msiexec.exe' -ArgumentList {} -Verb RunAs -Wait -PassThru; exit $p.ExitCode",
        ps_quote(&arg)
    );
    let result = run_powershell(&script);
    let _ = fs::remove_file(&msi_path);
    result?;
    if wireguard_exe().is_none() {
        return Err("WireGuard installer finished, but wireguard.exe was not found. Try again or install WireGuard manually.".to_string());
    }
    Ok("WireGuard installed.".to_string())
}

#[tauri::command]
fn start_tunnel() -> Result<String, String> {
    let exe = wireguard_exe().ok_or_else(|| "WireGuard for Windows is not installed yet. Click Install WireGuard first.".to_string())?;
    let cfg = wg_config_path();
    if !cfg.exists() {
        return Err("Download your WireGuard config first.".to_string());
    }
    let arg = format!("/installtunnelservice \"{}\"", cfg.to_string_lossy());
    let script = format!(
        "$p = Start-Process -FilePath {} -ArgumentList {} -Verb RunAs -Wait -PassThru; exit $p.ExitCode",
        ps_quote(&exe.to_string_lossy()),
        ps_quote(&arg)
    );
    run_powershell(&script)?;
    Ok("WireGuard tunnel started (tunnel name: dsthost).".to_string())
}

#[tauri::command]
fn stop_tunnel() -> Result<String, String> {
    let exe = wireguard_exe().ok_or_else(|| "WireGuard for Windows is not installed.".to_string())?;
    let arg = "/uninstalltunnelservice dsthost";
    let script = format!(
        "$p = Start-Process -FilePath {} -ArgumentList {} -Verb RunAs -Wait -PassThru; exit $p.ExitCode",
        ps_quote(&exe.to_string_lossy()),
        ps_quote(arg)
    );
    run_powershell(&script)?;
    Ok("WireGuard tunnel stopped.".to_string())
}

#[tauri::command]
fn launch_dst() -> Result<String, String> {
    let mut cmd = Command::new("cmd");
    cmd.args(["/C", "start", "", "steam://rungameid/322330"]);
    hide_window(&mut cmd);
    cmd.spawn().map_err(|e| format!("Failed to launch DST: {e}"))?;
    Ok("Requested Steam to launch Don't Starve Together.".to_string())
}

#[tauri::command]
fn open_url(url: String) -> Result<String, String> {
    let url = url.trim().to_string();
    if !(url.starts_with("http://") || url.starts_with("https://")) {
        return Err("Only http:// and https:// URLs are allowed.".to_string());
    }
    let mut cmd = Command::new("cmd");
    cmd.args(["/C", "start", "", &url]);
    hide_window(&mut cmd);
    cmd.spawn().map_err(|e| format!("Failed to open browser: {e}"))?;
    Ok(url)
}

#[tauri::command]
fn copy_text(text: String) -> Result<(), String> {
    let b64 = base64::engine::general_purpose::STANDARD.encode(text.as_bytes());
    let script = format!(
        "$t=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{b64}')); Set-Clipboard -Value $t"
    );
    run_powershell(&script)?;
    Ok(())
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct PresenceProbe {
    local_ip: Option<String>,
    steam_playing: Option<String>,
    dst_running: bool,
}

fn local_ip_address() -> Option<String> {
    let socket = std::net::UdpSocket::bind("0.0.0.0:0").ok()?;
    socket.connect("8.8.8.8:80").ok()?;
    socket.local_addr().ok().map(|a| a.ip().to_string())
}

fn process_list_text() -> String {
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        const CREATE_NO_WINDOW: u32 = 0x08000000;
        Command::new("tasklist")
            .args(["/FO", "CSV", "/NH"])
            .creation_flags(CREATE_NO_WINDOW)
            .output()
            .ok()
            .map(|o| String::from_utf8_lossy(&o.stdout).to_string())
            .unwrap_or_default()
    }
    #[cfg(not(windows))]
    {
        Command::new("ps")
            .args(["-eo", "comm"])
            .output()
            .ok()
            .map(|o| String::from_utf8_lossy(&o.stdout).to_string())
            .unwrap_or_default()
    }
}

#[tauri::command]
fn probe_presence() -> PresenceProbe {
    let processes = process_list_text().to_ascii_lowercase();
    let dst_running = processes.contains("dontstarve");
    let steam_running = processes.contains("steam.exe") || processes.contains("\nsteam\n");
    let steam_playing = if dst_running {
        Some("Don't Starve Together".to_string())
    } else if steam_running {
        Some("Steam".to_string())
    } else {
        None
    };
    PresenceProbe {
        local_ip: local_ip_address(),
        steam_playing,
        dst_running,
    }
}

const TRAY_SHOW_ID: &str = "tray-show";
const TRAY_QUIT_ID: &str = "tray-quit";

fn show_main_window(app: &AppHandle) {
    if let Some(window) = app.get_webview_window("main") {
        let _ = window.show();
        let _ = window.unminimize();
        let _ = window.set_focus();
    }
}

fn setup_tray(app: &tauri::App) -> tauri::Result<()> {
    let show = MenuItem::with_id(app, TRAY_SHOW_ID, "Show DST Hosting Player", true, None::<&str>)?;
    let quit = MenuItem::with_id(app, TRAY_QUIT_ID, "Quit (stop app)", true, None::<&str>)?;
    let menu = Menu::with_items(app, &[&show, &quit])?;
    let mut builder = TrayIconBuilder::with_id("dst-hosting-player-tray")
        .menu(&menu)
        .tooltip("DST Hosting Player")
        .show_menu_on_left_click(false)
        .on_menu_event(|app, event| match event.id().as_ref() {
            TRAY_SHOW_ID => show_main_window(app),
            TRAY_QUIT_ID => app.exit(0),
            _ => {}
        })
        .on_tray_icon_event(|tray, event| match event {
            TrayIconEvent::Click {
                button: MouseButton::Left,
                button_state: MouseButtonState::Up,
                ..
            }
            | TrayIconEvent::DoubleClick {
                button: MouseButton::Left,
                ..
            } => show_main_window(tray.app_handle()),
            _ => {}
        });
    if let Some(icon) = app.default_window_icon() {
        builder = builder.icon(icon.clone());
    }
    builder.build(app)?;
    Ok(())
}

#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    tauri::Builder::default()
        .plugin(tauri_plugin_single_instance::init(|app, _args, _cwd| {
            show_main_window(app);
        }))
        .setup(|app| {
            setup_tray(app)?;
            Ok(())
        })
        .on_window_event(|window, event| {
            if let WindowEvent::CloseRequested { api, .. } = event {
                api.prevent_close();
                let _ = window.hide();
            }
        })
        .invoke_handler(tauri::generate_handler![
            detect_mods_folder,
            check_installed_mods,
            install_mod_zip,
            save_wg_config,
            load_wg_config,
            wg_status,
            install_wireguard,
            start_tunnel,
            stop_tunnel,
            launch_dst,
            open_url,
            copy_text,
            probe_presence,
            scan_local_worlds,
            prepare_world_zip_base64,
        ])
        .run(tauri::generate_context!())
        .expect("error while running DST Hosting Player");
}

#[cfg(test)]
mod tests {
    use super::*;

    fn temp_root(label: &str) -> PathBuf {
        let nonce = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .unwrap_or_default()
            .as_nanos();
        let path = std::env::temp_dir().join(format!(
            "dsthost-player-test-{label}-{}-{nonce}",
            std::process::id()
        ));
        fs::create_dir_all(&path).unwrap();
        path
    }

    fn zip_bytes(entries: &[(&str, &[u8])]) -> Vec<u8> {
        let mut buffer = Cursor::new(Vec::new());
        {
            let mut writer = ZipWriter::new(&mut buffer);
            let options = SimpleFileOptions::default().compression_method(CompressionMethod::Deflated);
            for (name, data) in entries {
                writer.start_file(*name, options).unwrap();
                writer.write_all(data).unwrap();
            }
            writer.finish().unwrap();
        }
        buffer.into_inner()
    }

    #[test]
    fn install_mod_zip_extracts_top_level_folder_and_verifies_hash() {
        let root = temp_root("valid");
        let bytes = zip_bytes(&[
            ("coolmod/modinfo.lua", b"name = \"coolmod\"\n"),
            ("coolmod/scripts/modmain.lua", b"-- main\n"),
        ]);
        let sha = sha256_hex(&bytes);
        let encoded = base64::engine::general_purpose::STANDARD.encode(&bytes);
        let installed = install_mod_zip(encoded, "suggested".into(), sha.clone(), root.to_string_lossy().to_string()).unwrap();
        assert_eq!(installed.name, "coolmod");
        assert_eq!(installed.sha256, sha);
        assert_eq!(installed.files, 2);
        assert_eq!(fs::read_to_string(root.join("coolmod").join("modinfo.lua")).unwrap(), "name = \"coolmod\"\n");
        assert!(root.join("coolmod.zip").exists());
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn check_installed_mods_reports_missing_and_available_updates() {
        let root = temp_root("modcheck");
        let bytes = zip_bytes(&[("coolmod/modinfo.lua", b"name = \"coolmod\"\nversion = \"1.0.0\"\n")]);
        let sha = sha256_hex(&bytes);
        let encoded = base64::engine::general_purpose::STANDARD.encode(&bytes);
        install_mod_zip(encoded, "coolmod".into(), sha.clone(), root.to_string_lossy().to_string()).unwrap();
        let req = |name: &str, sha: &str, version: &str| RequiredMod {
            name: name.into(),
            sha256: sha.into(),
            version: version.into(),
        };
        let same = check_installed_mods(
            root.to_string_lossy().to_string(),
            vec![req("coolmod", &sha, "1.0.0")],
        );
        assert_eq!(same.len(), 1);
        assert!(same[0].installed);
        assert!(!same[0].needs_update);

        let newer = check_installed_mods(
            root.to_string_lossy().to_string(),
            vec![req("coolmod", &"ab".repeat(32), "2.0.0")],
        );
        assert!(newer[0].installed);
        assert!(newer[0].needs_update);

        let missing = check_installed_mods(
            root.to_string_lossy().to_string(),
            vec![req("absent", &sha, "1.0.0")],
        );
        assert!(!missing[0].installed);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn install_mod_zip_uses_suggested_name_for_root_modinfo() {
        let root = temp_root("rootmod");
        let bytes = zip_bytes(&[("modinfo.lua", b"name = \"rootmod\"\n")]);
        let sha = sha256_hex(&bytes);
        let encoded = base64::engine::general_purpose::STANDARD.encode(&bytes);
        let installed = install_mod_zip(encoded, "SuggestedMod.zip".into(), sha, root.to_string_lossy().to_string()).unwrap();
        assert_eq!(installed.name, "SuggestedMod");
        assert!(root.join("SuggestedMod").join("modinfo.lua").exists());
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn install_mod_zip_rejects_bad_hash_unsafe_paths_and_missing_modinfo() {
        let root = temp_root("reject");
        let bytes = zip_bytes(&[("mod/modinfo.lua", b"name = \"mod\"\n")]);
        let encoded = base64::engine::general_purpose::STANDARD.encode(&bytes);
        let err = install_mod_zip(encoded.clone(), "mod".into(), "00".repeat(32), root.to_string_lossy().to_string()).unwrap_err();
        assert!(err.contains("SHA-256 mismatch"), "{err}");

        let unsafe_bytes = zip_bytes(&[
            ("../evil.txt", b"nope"),
            ("mod/modinfo.lua", b"name = \"mod\"\n"),
        ]);
        let unsafe_sha = sha256_hex(&unsafe_bytes);
        let unsafe_encoded = base64::engine::general_purpose::STANDARD.encode(&unsafe_bytes);
        let err = install_mod_zip(unsafe_encoded, "mod".into(), unsafe_sha, root.to_string_lossy().to_string()).unwrap_err();
        assert!(err.contains("unsafe path"), "{err}");

        let no_modinfo = zip_bytes(&[("mod/readme.txt", b"hello")]);
        let no_sha = sha256_hex(&no_modinfo);
        let no_encoded = base64::engine::general_purpose::STANDARD.encode(&no_modinfo);
        let err = install_mod_zip(no_encoded, "mod".into(), no_sha, root.to_string_lossy().to_string()).unwrap_err();
        assert!(err.contains("modinfo.lua"), "{err}");
        assert!(!root.join("mod").exists());
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn scan_worlds_in_detects_cloud_and_local_clusters() {
        let root = temp_root("scanworlds");
        let cloud = root
            .join("12345")
            .join("CloudSaves")
            .join("75074B99A57B3147");
        fs::create_dir_all(&cloud).unwrap();
        fs::write(
            cloud.join("cluster.ini"),
            "[NETWORK]\ncluster_name = NewDarwin\n[SHARD]\nshard_enabled = true\n",
        )
        .unwrap();
        fs::write(
            cloud.join("Master.zip"),
            zip_bytes(&[("save/saveindex", b"master-data")]),
        )
        .unwrap();
        fs::write(
            cloud.join("Caves.zip"),
            zip_bytes(&[("save/saveindex", b"caves-data")]),
        )
        .unwrap();

        let local = root.join("12345").join("Cluster_Local");
        fs::create_dir_all(local.join("Master").join("save")).unwrap();
        fs::create_dir_all(local.join("Caves").join("save")).unwrap();
        fs::write(
            local.join("cluster.ini"),
            "[NETWORK]\ncluster_name = Local World\n[SHARD]\nshard_enabled = true\n",
        )
        .unwrap();
        fs::write(local.join("Master").join("save").join("saveindex"), "m").unwrap();
        fs::write(local.join("Caves").join("save").join("saveindex"), "c").unwrap();
        fs::write(local.join("Master").join("server_log.txt"), "ignore").unwrap();
        fs::create_dir_all(root.join("12345").join("client_save")).unwrap();

        let worlds = scan_worlds_in(&root);
        assert_eq!(worlds.len(), 2);
        let cloud_world = worlds.iter().find(|w| w.name == "NewDarwin").unwrap();
        assert_eq!(cloud_world.storage, "Cloud save");
        assert_eq!(cloud_world.world_id, "75074B99A57B3147");
        assert_eq!(cloud_world.account_id, "12345");
        assert!(cloud_world.has_caves);
        assert!(cloud_world.size_bytes > 0);

        let local_world = worlds.iter().find(|w| w.name == "Local World").unwrap();
        assert_eq!(local_world.storage, "Local cluster");
        assert!(local_world.has_caves);

        let cloud_prepared = prepare_world_upload(&cloud).unwrap();
        let bytes = base64::engine::general_purpose::STANDARD
            .decode(cloud_prepared.base64.as_bytes())
            .unwrap();
        let mut zip = ZipArchive::new(Cursor::new(bytes)).unwrap();
        let mut names: Vec<String> = (0..zip.len())
            .map(|i| zip.by_index(i).unwrap().name().to_string())
            .collect();
        names.sort();
        assert_eq!(names, vec!["Caves.zip", "Master.zip", "cluster.ini"]);

        let local_prepared = prepare_world_upload(&local).unwrap();
        let bytes = base64::engine::general_purpose::STANDARD
            .decode(local_prepared.base64.as_bytes())
            .unwrap();
        let mut zip = ZipArchive::new(Cursor::new(bytes)).unwrap();
        let mut names: Vec<String> = (0..zip.len())
            .map(|i| zip.by_index(i).unwrap().name().to_string())
            .collect();
        names.sort();
        assert!(names.contains(&"cluster.ini".to_string()));
        assert!(names.contains(&"Master/save/saveindex".to_string()));
        assert!(names.contains(&"Caves/save/saveindex".to_string()));
        assert!(!names.iter().any(|n| n.contains("server_log")));

        let invalid = root.join("12345").join("not-a-world");
        fs::create_dir_all(&invalid).unwrap();
        assert!(prepare_world_upload(&invalid).is_err());
        let _ = fs::remove_dir_all(&root);
    }
}
