# Chart

Stack: React 19 + Vite + Tauri Windows apps (Admin, Player) sharing `apps/shared/`; ASP.NET Core panel with plain HTML/CSS/JS in `src/DSTHosting.Panel/wwwroot`; matching static DST Wiki in `apps/wiki` (already treated, not part of this edit).
Platforms: Web (panel; desktop 1280/1440 and phone 375+) and Windows desktop (Admin and Player; keyboard and mouse, minimum 1060px).
Visits: on

## Top tasks
1. Connect to the VPS, check server health, install/update DST or the panel, and see honest service state (Admin > Connect/Install/Server).
2. Approve users, handle mods, load/save/roll back worlds, run console commands (Admin Views and Panel).
3. Start/stop the server, open the tunnel, and launch DST with the right connect command (Player > Home).
4. Install or update required server mods and import local worlds (Player > Mods/Import/Account).

## Users and context
Server owners and mods at a keyboard maintaining a live VPS; players at the same desk launching DST; occasional phone checks of the public status and commands reference. The server may be Iranian and play may continue through an internet blackout, so status and offline instructions must be unambiguous.

## Brand
- Family: an ink-and-embers field ledger. Parchment/ink with rust accent (same palette family as `apps/wiki`); dark mode is lamp-black, light mode is warm paper. Tokens live in the shared stylesheet and panel stylesheet.
- Type: system serif (Iowan/Palatino/Georgia) for page and section titles, system sans for labels and controls, monospace for commands, addresses, ports and IDs.
- Keep: flat surfaces, hairline rules, dense data typography, real state words, no gradients, no glow, no decorative dots, no emoji icons, no nested cards.
- Signature: a flat rust flame mark and thin ruled ledger rows; the transfer card keeps its approved gold progress-square language, flattened into the same system.
- Keep existing navigation labels, screen order, panel URLs and action handlers. Do not move a core action while restyling.

## Accepted
- `transfer-card` gold progress wall: the approved LocalShare-style transfer card keeps its square progress animation; restyled without glows/gradients.
- `dialog` confirmation for destructive actions remains because these actions cannot be undone in DST; inline undo is not available for server state.
- `vendor icons`: existing line-icon set remains; emoji/unicode pseudo-icons are removed from UI copy.

## Accepted (unslop implementation, 2026-12-24)
- `clickable-div` on Admin modal backdrop/card removed: destructive confirmation dialogs no longer close on a stray backdrop click, and use explicit Cancel (focused) plus Escape instead. This intentionally drops the old backdrop `onClick cancelModal` and card `onClick stopPropagation` handlers so keyboard and pointer users get the same deliberate close path.

## Off limits
- Panel API paths, data field names, Tauri command names, install/uninstall scripts, WireGuard behavior, permissions and bootstrapping.
- Existing deep-link/route behavior and persisted localStorage keys.
- `apps/wiki/` data and generated site (already unslopped in its own chart).
