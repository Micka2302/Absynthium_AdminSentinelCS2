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

Le dépôt `Absynthium_Menu` doit être présent à côté de ce dépôt.

```powershell
dotnet build .\Absynthium_AdminSentinel\Absynthium_AdminSentinel.csproj
```

## Dépendance menu

- Le menu `css_sentinel` utilise la capability `menu:nfcore` d'`Absynthium_Menu`.
- `Absynthium_MenuCore` doit être chargé sur le serveur avec `Absynthium_MenuApi` dans le dossier `shared`.
- `compile.ps1` compile aussi le dépôt voisin `../Absynthium_Menu` et l'intègre au package final dans :
  - `compiled/counterstrikesharp/plugins/Absynthium_MenuCore`
  - `compiled/counterstrikesharp/shared/Absynthium_MenuApi`
