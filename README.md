# Absynthium_AdminSentinel

Port CounterStrikeSharp du plugin SourceMod `AdminSentinel`.

## Fonctionnalités portées

- `css_enemyvoice`
- `css_enemychat`
- `css_talktoserver`
- `css_alltalk`
- `admin_voice <0|1>`
- Surveillance du chat ennemi (`say` / `say_team`)
- Support `at`, `/at`, `alltalk` dans le chat
- Cvars :
  - `sm_admin_sentinel_version`
  - `sv_admin_sentinel_startup`

## Permissions CounterStrikeSharp utilisées

- `@css/ban` (équivalent de `ADMFLAG_BAN`)
- `@css/chat` (équivalent de `ADMFLAG_CHAT`)
- `@css/root` (root)

## Build

```powershell
dotnet build .\Absynthium_AdminSentinel\Absynthium_AdminSentinel.csproj
```

## DÃ©pendances menu

- Le menu `css_sentinel` utilise `SharpModMenu` via `CSSUniversalMenuAPI`.
- `SharpModMenu` doit Ãªtre chargÃ© sur le serveur pour ouvrir le menu Sentinel.
- `compile.ps1` build aussi `SharpModMenu` (si le repo voisin `../SharpModMenu` existe) et le stage dans:
  - `compiled/counterstrikesharp/plugins/SharpModMenu`
  - `compiled/counterstrikesharp/shared/SharpModMenu`
- `CSSUniversalMenuAPI.dll` est stage dans:
  - `compiled/counterstrikesharp/shared/CSSUniversalMenuAPI` (format shared chargeable par CounterStrikeSharp)
  - `compiled/counterstrikesharp/shared/SharpModMenu` (copie de compatibilitÃ©)

