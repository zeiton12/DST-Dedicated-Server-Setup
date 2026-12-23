#!/usr/bin/env bash
# End-to-end smoke test for the panel API in mock mode.
# Usage: build/smoke-test.sh [base-url]
set -euo pipefail
BASE="${1:-http://127.0.0.1:5099}"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
cd "$WORK"

say() { printf '\033[1;36m[smoke]\033[0m %s\n' "$*"; }
jqget() { jq -r "$1"; }
http_code() { curl -sS -o resp.tmp -w '%{http_code}' "$@"; }

say "UI assets"
curl -fsS "$BASE/" | grep -q "DST Hosting Panel"
curl -fsS "$BASE/app.js" | grep -q "loadStatus"
curl -fsS "$BASE/styles.css" | grep -q -e "--panel"

say "public health"
curl -fsS "$BASE/api/health" | tee health.json | jq -e '.status == "ok" and .mock == true' >/dev/null

say "login (wrong + right)"
code=$(http_code -X POST "$BASE/api/auth/login" -H 'Content-Type: application/json' -d '{"username":"admin","password":"nope"}')
[ "$code" = "401" ]
TOKEN=$(curl -fsS -X POST "$BASE/api/auth/login" -H 'Content-Type: application/json' -d '{"username":"admin","password":"secret123"}' | jq -r .token)
[ -n "$TOKEN" ] && [ "$TOKEN" != "null" ]
AUTH="Authorization: Bearer $TOKEN"

say "status / start / console / logs"
curl -fsS "$BASE/api/status" -H "$AUTH" | jq -e '.mock == true' >/dev/null
curl -fsS -X POST "$BASE/api/server/start" -H "$AUTH" | jq -e '.success == true' >/dev/null
curl -fsS "$BASE/api/status" -H "$AUTH" | jq -e '.master.active == true and (.ports[] | select(.port==10999) | .listening) == true' >/dev/null
curl -fsS -X POST "$BASE/api/console" -H "$AUTH" -H 'Content-Type: application/json' -d '{"shard":"Master","command":"c_announce(\"smoke\")"}' | jq -e '.success == true' >/dev/null
curl -fsS "$BASE/api/logs?shard=Master&lines=50" -H "$AUTH" | grep -q "c_announce"

say "config get/save"
curl -fsS "$BASE/api/config/cluster" -H "$AUTH" | jq -r .content > cluster.ini
grep -q "cluster_name" cluster.ini
sed -i 's/cluster_name = .*/cluster_name = Smoke Server/' cluster.ini
curl -fsS -X PUT "$BASE/api/config/cluster" -H "$AUTH" -H 'Content-Type: application/json' --data "$(jq -n --rawfile c cluster.ini '{content:$c}')" | jq -e '.success == true' >/dev/null
curl -fsS "$BASE/api/config/cluster" -H "$AUTH" | jq -r .content | grep -q "Smoke Server"

say "registration: pending account, approval gate, peer release, revoke"
curl -fsS "$BASE/api/auth/config" | jq -e '.open == true' >/dev/null
curl -fsS -X POST "$BASE/api/auth/register" -H 'Content-Type: application/json' -d '{"username":"newbie","password":"newpass1"}' | tee reg.json | jq -e '.username == "newbie" and .status == "pending" and .role == "user"' >/dev/null
NEWID=$(jq -r .id reg.json)
NTOKEN=$(curl -fsS -X POST "$BASE/api/auth/login" -H 'Content-Type: application/json' -d '{"username":"newbie","password":"newpass1"}' | jq -r .token)
[ -n "$NTOKEN" ] && [ "$NTOKEN" != "null" ]
curl -fsS "$BASE/api/auth/me" -H "Authorization: Bearer $NTOKEN" | jq -e '.status == "pending"' >/dev/null
code=$(http_code "$BASE/api/peers/self" -H "Authorization: Bearer $NTOKEN")
[ "$code" = "403" ]
curl -fsS "$BASE/api/users/$NEWID/approve" -X POST -H "$AUTH" | jq -e '.status == "approved" and .approvedAt != null' >/dev/null
curl -fsS "$BASE/api/peers/self" -H "Authorization: Bearer $NTOKEN" | tee self.json | jq -e '.name == "newbie" and .address == "10.8.0.2/24"' >/dev/null
grep -q "Endpoint = 203.0.113.10:51820" self.json
grep -q "AllowedIPs = 10.8.0.0/24" self.json
curl -fsS "$BASE/api/peers" -H "$AUTH" | jq -e --argjson uid "$NEWID" 'any(.[]; .userId == $uid and .userApproved == true)' >/dev/null
curl -fsS "$BASE/api/users/$NEWID/revoke" -X POST -H "$AUTH" | jq -e '.success == true' >/dev/null
code=$(http_code "$BASE/api/peers/self" -H "Authorization: Bearer $NTOKEN")
[ "$code" = "401" ]
curl -fsS "$BASE/api/peers" -H "$AUTH" | jq -e 'length == 0' >/dev/null
code=$(http_code -X POST "$BASE/api/auth/login" -H 'Content-Type: application/json' -d '{"username":"newbie","password":"newpass1"}')
[ "$code" = "403" ]
curl -fsS -X POST "$BASE/api/settings/registration" -H "$AUTH" -H 'Content-Type: application/json' -d '{"open":false}' | jq -e '.open == false' >/dev/null
code=$(http_code -X POST "$BASE/api/auth/register" -H 'Content-Type: application/json' -d '{"username":"closed1","password":"secret1"}')
[ "$code" = "403" ]
curl -fsS -X POST "$BASE/api/settings/registration" -H "$AUTH" -H 'Content-Type: application/json' -d '{"open":true}' | jq -e '.open == true' >/dev/null

say "users: create, login, role check, password change"
curl -fsS -X POST "$BASE/api/users" -H "$AUTH" -H 'Content-Type: application/json' -d '{"username":"player1","password":"hunter22","role":"user"}' | jq -e '.username == "player1" and .role == "user"' >/dev/null
UTOKEN=$(curl -fsS -X POST "$BASE/api/auth/login" -H 'Content-Type: application/json' -d '{"username":"player1","password":"hunter22"}' | jq -r .token)
code=$(http_code -X POST "$BASE/api/server/stop" -H "Authorization: Bearer $UTOKEN")
[ "$code" = "403" ]
curl -fsS "$BASE/api/status" -H "Authorization: Bearer $UTOKEN" >/dev/null
curl -fsS -X POST "$BASE/api/auth/change-password" -H "Authorization: Bearer $UTOKEN" -H 'Content-Type: application/json' -d '{"currentPassword":"hunter22","newPassword":"hunter33"}' | jq -e '.success == true' >/dev/null
UTOKEN=$(curl -fsS -X POST "$BASE/api/auth/login" -H 'Content-Type: application/json' -d '{"username":"player1","password":"hunter33"}' | jq -r .token)
[ -n "$UTOKEN" ] && [ "$UTOKEN" != "null" ]

say "mods: upload, public list, enable, overrides, download"
python - <<'PY'
import zipfile
with zipfile.ZipFile('smoke-mod.zip','w') as z:
    z.writestr('smokemod/modinfo.lua', 'name = "smokemod"\n')
    z.writestr('smokemod/modmain.lua', '-- smoke\n')
PY
curl -fsS -X POST "$BASE/api/mods/upload" -H "$AUTH" -F "file=@smoke-mod.zip" | tee mod.json | jq -e '.name == "smokemod"' >/dev/null
SHA=$(jq -r .sha256 mod.json)
curl -fsS "$BASE/api/public/mods" | jq -e '.[0].name == "smokemod"' >/dev/null
curl -fsS -X POST "$BASE/api/mods/enable" -H "$AUTH" -H 'Content-Type: application/json' -d '{"enabled":["smokemod"]}' | jq -e '.success == true' >/dev/null
curl -fsS "$BASE/api/mods" -H "$AUTH" | jq -e '.[0].enabled == true' >/dev/null
curl -fsS "$BASE/api/public/mods/smokemod/download" -o downloaded.zip
ACTUAL=$(python -c "import hashlib;print(hashlib.sha256(open('downloaded.zip','rb').read()).hexdigest())" | tr -d '\r')
[ "$ACTUAL" = "$SHA" ]
python - <<'PY'
import zipfile
z = zipfile.ZipFile('downloaded.zip')
assert 'smokemod/modinfo.lua' in z.namelist(), z.namelist()
PY

say "world: stop, new world with caves, export"
curl -fsS -X POST "$BASE/api/server/stop" -H "$AUTH" | jq -e '.success == true' >/dev/null
curl -fsS -X POST "$BASE/api/world/new" -H "$AUTH" -H 'Content-Type: application/json' -d '{"preset":"SURVIVAL_TOGETHER","enableCaves":true,"seed":"s1"}' | jq -e '.success == true' >/dev/null
curl -fsS "$BASE/api/world" -H "$AUTH" | jq -e '.preset == "SURVIVAL_TOGETHER" and .cavesEnabled == true' >/dev/null
curl -fsS "$BASE/api/world/export" -H "$AUTH" -o world.zip
python -c "import zipfile; z=zipfile.ZipFile('world.zip'); assert 'cluster.ini' in z.namelist(); assert 'Master/worldgenoverride.lua' in z.namelist()"

say "backups: create, list, restore"
curl -fsS -X POST "$BASE/api/backups" -H "$AUTH" | tee backup.json | jq -e '.name | startswith("backup-")' >/dev/null
BNAME=$(jq -r .name backup.json)
curl -fsS "$BASE/api/backups" -H "$AUTH" | jq -e --arg n "$BNAME" 'any(.[]; .name == $n)' >/dev/null
curl -fsS -X POST "$BASE/api/backups/$BNAME/restore" -H "$AUTH" | jq -e '.success == true' >/dev/null

say "world slots: save current, list, load, delete"
curl -fsS -X POST "$BASE/api/server/start" -H "$AUTH" | jq -e '.success == true' >/dev/null
curl -fsS -X POST "$BASE/api/server/stop" -H "$AUTH" | jq -e '.success == true' >/dev/null
curl -fsS -X POST "$BASE/api/worlds" -H "$AUTH" -H 'Content-Type: application/json' -d '{"name":"smoke-world"}' | jq -e '.success == true' >/dev/null
curl -fsS "$BASE/api/worlds" -H "$AUTH" | jq -e 'any(.[]; .name == "smoke-world" and .masterPreset == "SURVIVAL_TOGETHER")' >/dev/null
curl -fsS "$BASE/api/worlds/smoke-world/download" -H "$AUTH" -o smoke-world.zip
python -c "import zipfile; z=zipfile.ZipFile('smoke-world.zip'); names=z.namelist(); assert 'world.json' in names; assert any(n.startswith('Master/save/') for n in names)"
curl -fsS -X POST "$BASE/api/worlds/smoke-world/load" -H "$AUTH" | jq -e '.success == true' >/dev/null
curl -fsS -X DELETE "$BASE/api/worlds/smoke-world" -H "$AUTH" | jq -e '.success == true' >/dev/null
curl -fsS "$BASE/api/worlds" -H "$AUTH" | jq -e 'length == 0' >/dev/null

say "player world import: approved player uploads CloudSave ZIP into Hosting saved worlds"
python - <<'PY'
import io, zipfile
master = io.BytesIO()
with zipfile.ZipFile(master, 'w') as z:
    z.writestr('save/saveindex', 'import-master')
    z.writestr('leveldataoverride.lua', 'return {\n id="SURVIVAL_TOGETHER",\n name="Survival",\n desc="Smoke",\n location="forest",\n overrides={}\n}\n')
with zipfile.ZipFile('cloud-import.zip', 'w') as z:
    z.writestr('cluster.ini', '[NETWORK]\ncluster_name = Imported Smoke\n[SHARD]\nshard_enabled = false\n')
    z.writestr('Master.zip', master.getvalue())
PY
curl -fsS -X POST "$BASE/api/worlds/import" -H "Authorization: Bearer $UTOKEN" -F "file=@cloud-import.zip" | tee imported-world.json | jq -e '.success == true and (.output | contains("Imported-Smoke"))' >/dev/null
curl -fsS "$BASE/api/worlds" -H "$AUTH" | jq -e 'any(.[]; .name == "Imported-Smoke" and .clusterName == "Imported Smoke")' >/dev/null
curl -fsS -X DELETE "$BASE/api/worlds/Imported-Smoke" -H "$AUTH" | jq -e '.success == true' >/dev/null

say "hosting: settings, schema, presets, mod configs, regenerate"
curl -fsS "$BASE/hosting-schema.json" | jq -e '(.cluster | length) > 0 and (.world | length) > 100' >/dev/null
curl -fsS "$BASE/api/hosting/settings" -H "$AUTH" | jq -e '.cluster.cluster_name != null and .masterPreset != null' >/dev/null
curl -fsS -X PUT "$BASE/api/hosting/settings" -H "$AUTH" -H 'Content-Type: application/json' -d '{"cluster":{"cluster_name":"Smoke Server","cluster_description":"smoke","visibility":"local_only","game_mode":"endless","pvp":"true","max_players":"8","pause_when_empty":"false","vote_enabled":"false","cluster_password":"pw12345678","whitelist_slots":"1","cluster_language":"en","tick_rate":"20","max_snapshots":"6","autosaver_enabled":"true","console_enabled":"true","clan_id":""},"masterPreset":"SURVIVAL_TOGETHER","cavesPreset":"DST_CAVE","seed":"seed-x","masterOverrides":{"season_start":"winter","krampus":"often"},"cavesOverrides":{"acidrain_enabled":"always"},"cavesEnabled":true}' | jq -e '.success == true' >/dev/null
curl -fsS "$BASE/api/hosting/settings" -H "$AUTH" | jq -e '.cluster.cluster_name == "Smoke Server" and .cluster.visibility == "local_only" and .cavesEnabled == true and .masterOverrides.season_start == "winter" and .cavesOverrides.acidrain_enabled == "always"' >/dev/null
curl -fsS -X POST "$BASE/api/hosting/presets" -H "$AUTH" -H 'Content-Type: application/json' -d '{"name":"Smoke Preset","masterPreset":"COMPLETE_DARKNESS","cavesPreset":"DST_CAVE","masterOverrides":{"krampus":"never"},"cavesOverrides":{"acidrain_enabled":"none"}}' | jq -e '.success == true' >/dev/null
curl -fsS "$BASE/api/hosting/presets" -H "$AUTH" | jq -e 'any(.[]; .name == "Smoke Preset" and .builtIn == false)' >/dev/null
curl -fsS -X POST "$BASE/api/hosting/presets/Smoke%20Preset/apply" -H "$AUTH" | jq -e '.success == true' >/dev/null
curl -fsS "$BASE/api/hosting/settings" -H "$AUTH" | jq -e '.masterPreset == "COMPLETE_DARKNESS" and .masterOverrides.krampus == "never"' >/dev/null
curl -fsS -X DELETE "$BASE/api/hosting/presets/Smoke%20Preset" -H "$AUTH" | jq -e '.success == true' >/dev/null
curl -fsS "$BASE/api/hosting/mods" -H "$AUTH" | jq -e 'any(.[]; .name == "smokemod" and .enabled == true)' >/dev/null
curl -fsS -X PUT "$BASE/api/hosting/mods" -H "$AUTH" -H 'Content-Type: application/json' -d '{"mods":[{"name":"smokemod","enabled":true,"configuration":{}}]}' | jq -e '.success == true' >/dev/null
curl -fsS -X POST "$BASE/api/hosting/world/generate" -H "$AUTH" | jq -e '.success == true' >/dev/null

say "wireguard peers: auto-provisioned for approved player, self config, delete"
curl -fsS "$BASE/api/peers" -H "$AUTH" | tee peers.json | jq -e 'length == 1 and .[0].name == "player1" and .[0].assignedIp == "10.8.0.2" and .[0].userId != null' >/dev/null
curl -fsS "$BASE/api/peers/self" -H "Authorization: Bearer $UTOKEN" | tee self.json | jq -e '.name == "player1" and .address == "10.8.0.2/24"' >/dev/null
grep -q "Endpoint = 203.0.113.10:51820" self.json
grep -q "AllowedIPs = 10.8.0.0/24" self.json
PID=$(jq -r '.[0].id' peers.json)
curl -fsS -X DELETE "$BASE/api/peers/$PID" -H "$AUTH" | jq -e '.success == true' >/dev/null
code=$(http_code "$BASE/api/peers/self" -H "Authorization: Bearer $UTOKEN")
[ "$code" = "404" ]

say "online mode: token requirement, rename, direct join password, no WireGuard"
curl -fsS "$BASE/api/join" -H "Authorization: Bearer $UTOKEN" | jq -e '.mode == "offline" and .requiresTunnel == true and .password == null and .connectHost == "10.8.0.1"' >/dev/null
curl -fsS "$BASE/api/cluster/settings" -H "$AUTH" | jq -e '.tokenPresent == false and .serverName == "Smoke Server" and .wireGuardConfigPresent == true' >/dev/null
curl -sS -X POST "$BASE/api/server/mode" -H "$AUTH" -H 'Content-Type: application/json' -d '{"mode":"online"}' | jq -e '.success == false and (.error | test("token"; "i"))' >/dev/null
code=$(http_code -X POST "$BASE/api/cluster/token" -H "$AUTH" -H 'Content-Type: application/json' -d '{"token":"c_connect 1.2.3.4 10999"}')
[ "$code" = "400" ]
curl -fsS -X POST "$BASE/api/cluster/token" -H "$AUTH" -H 'Content-Type: application/json' -d '{"token":"pds-g^KU_smokeToken1234567890"}' | jq -e '.success == true' >/dev/null
curl -fsS "$BASE/api/cluster/settings" -H "$AUTH" | jq -e '.tokenPresent == true' >/dev/null
curl -fsS -X POST "$BASE/api/cluster/name" -H "$AUTH" -H 'Content-Type: application/json' -d '{"name":"Smoke Server"}' | jq -e '.success == true' >/dev/null
curl -fsS -X POST "$BASE/api/server/mode" -H "$AUTH" -H 'Content-Type: application/json' -d '{"mode":"online"}' | jq -e '.success == true' >/dev/null
curl -fsS "$BASE/api/status" -H "$AUTH" | jq -e 'all(.ports[]; .port != 51820)' >/dev/null
curl -fsS -X POST "$BASE/api/auth/register" -H 'Content-Type: application/json' -d '{"username":"onlinepending","password":"secret1"}' | tee onreg.json | jq -e '.status == "pending"' >/dev/null
OPID=$(jq -r .id onreg.json)
OPTOKEN=$(curl -fsS -X POST "$BASE/api/auth/login" -H 'Content-Type: application/json' -d '{"username":"onlinepending","password":"secret1"}' | jq -r .token)
code=$(http_code "$BASE/api/join" -H "Authorization: Bearer $OPTOKEN")
[ "$code" = "403" ]
curl -fsS "$BASE/api/join" -H "Authorization: Bearer $UTOKEN" | tee join.json | jq -e '.mode == "online" and .requiresTunnel == false and .connectHost == "203.0.113.10" and .port == 10999 and (.password | length) >= 8 and .clusterName == "Smoke Server"' >/dev/null
PW=$(jq -r .password join.json)
curl -fsS -X POST "$BASE/api/users/$OPID/approve" -H "$AUTH" | jq -e '.status == "approved"' >/dev/null
curl -fsS "$BASE/api/join" -H "Authorization: Bearer $OPTOKEN" | jq -e --arg pw "$PW" '.password == $pw' >/dev/null
code=$(http_code "$BASE/api/peers/self" -H "Authorization: Bearer $OPTOKEN")
[ "$code" = "409" ]
curl -fsS "$BASE/api/peers" -H "$AUTH" | jq -e 'length == 0' >/dev/null
curl -fsS -X POST "$BASE/api/server/mode" -H "$AUTH" -H 'Content-Type: application/json' -d '{"mode":"offline"}' | jq -e '.success == true' >/dev/null
curl -fsS "$BASE/api/status" -H "$AUTH" | jq -e 'any(.ports[]; .port == 51820 and .listening == true)' >/dev/null
curl -fsS "$BASE/api/join" -H "Authorization: Bearer $UTOKEN" | jq -e '.mode == "offline" and .requiresTunnel == true and .password == null' >/dev/null
curl -fsS "$BASE/api/peers/self" -H "Authorization: Bearer $OPTOKEN" | jq -e '.name == "onlinepending"' >/dev/null
curl -fsS -X DELETE "$BASE/api/peers" -H "$AUTH" >/dev/null 2>&1 || true

say "updates"
curl -fsS "$BASE/api/updates" -H "$AUTH" | jq -e '.panelVersion != null' >/dev/null

say "logout invalidates token"
curl -fsS -X POST "$BASE/api/auth/logout" -H "$AUTH" | jq -e '.success == true' >/dev/null
code=$(http_code "$BASE/api/status" -H "$AUTH")
[ "$code" = "401" ]

say "ALL SMOKE CHECKS PASSED"
