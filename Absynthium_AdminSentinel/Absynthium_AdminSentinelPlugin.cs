using System.Globalization;
using System.Reflection;
using System.Text.Json;
using CSSUniversalMenuAPI;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Core.Translations;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Extensions;
using CounterStrikeSharp.API.Modules.Timers;
using Microsoft.Extensions.Logging;

namespace Absynthium.AdminSentinel;

[MinimumApiVersion(333)]
public sealed class Absynthium_AdminSentinelPlugin : BasePlugin
{
    private const string PluginVersion = "1.0.0";
    private const string PluginConfigFileName = "admin_sentinel_config.json";
    private const string LegacyPluginConfigFileName = "admin_sentinel_config.jsonc";
    private const string PrimaryPluginConfigDirectoryName = "Absynthium_AdminSentinel";
    private static readonly string[] SupportedPluginConfigFileNames = { PluginConfigFileName, LegacyPluginConfigFileName };

    private static readonly JsonSerializerOptions PluginConfigReadJsonOptions = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions PluginConfigWriteJsonOptions = new()
    {
        WriteIndented = true
    };

    private static readonly Type? SteamIdRuntimeType = typeof(AdminManager).Assembly.GetType("CounterStrikeSharp.API.Modules.Entities.SteamID", throwOnError: false);
    private static readonly MethodInfo? PlayerHasPermissionsBySteamIdMethod = typeof(AdminManager)
        .GetMethods(BindingFlags.Public | BindingFlags.Static)
        .FirstOrDefault(method =>
        {
            if (!string.Equals(method.Name, "PlayerHasPermissions", StringComparison.Ordinal))
            {
                return false;
            }

            var parameters = method.GetParameters();
            return parameters.Length == 2 &&
                   parameters[0].ParameterType.FullName == "CounterStrikeSharp.API.Modules.Entities.SteamID" &&
                   parameters[1].ParameterType == typeof(string[]);
        });
    private static readonly ConstructorInfo? SteamIdCtorUlong = SteamIdRuntimeType?.GetConstructor(new[] { typeof(ulong) });
    private static readonly ConstructorInfo? SteamIdCtorLong = SteamIdRuntimeType?.GetConstructor(new[] { typeof(long) });
    private static readonly ConstructorInfo? SteamIdCtorString = SteamIdRuntimeType?.GetConstructor(new[] { typeof(string) });
    private static readonly MethodInfo? SteamIdParseMethod = SteamIdRuntimeType?.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);

    private const string DefaultPermRoot = "@css/root";
    private const string DefaultPermEnemyMonitor = "@css/ban";
    private const string DefaultPermTalkToServer = "@css/chat";
    private const string DefaultPermAlltalk = "@css/chat";
    private const string DefaultPermAdminVoiceCommand = "@css/chat";
    private const string DefaultPermAdminVoiceAudience = "@css/ban";

    private const string DefaultCommandEnemyVoice = "css_enemyvoice";
    private const string DefaultCommandEnemyChat = "css_enemychat";
    private const string DefaultCommandTalkToServer = "css_talktoserver";
    private const string DefaultCommandAlltalk = "css_alltalk";
    private const string DefaultCommandAdminVoice = "admin_voice";
    private const string DefaultCommandOpenMenu = "css_sentinel";

    private sealed class PluginConfig
    {
        public bool Debug { get; set; } = false;
        public bool FullAlltalkEnabled { get; set; } = false;
        public int AutoAlltalkMaxPlayers { get; set; } = 0;
        public bool AllowMenuPermissionBypass { get; set; } = false;
        public PermissionConfig Permissions { get; set; } = new();
        public CommandConfig Commands { get; set; } = new();
    }

    private sealed class PermissionConfig
    {
        public string Root { get; set; } = DefaultPermRoot;
        public string MenuOpen { get; set; } = string.Empty;
        public string EnemyMonitor { get; set; } = DefaultPermEnemyMonitor;
        public string TalkToServer { get; set; } = DefaultPermTalkToServer;
        public string Alltalk { get; set; } = DefaultPermAlltalk;
        public string AdminVoiceCommand { get; set; } = DefaultPermAdminVoiceCommand;
        public string AdminVoiceAudience { get; set; } = DefaultPermAdminVoiceAudience;
    }

    private sealed class CommandConfig
    {
        public string EnemyVoice { get; set; } = DefaultCommandEnemyVoice;
        public string EnemyChat { get; set; } = DefaultCommandEnemyChat;
        public string TalkToServer { get; set; } = DefaultCommandTalkToServer;
        public string Alltalk { get; set; } = DefaultCommandAlltalk;
        public string AdminVoice { get; set; } = DefaultCommandAdminVoice;
        public string OpenMenu { get; set; } = DefaultCommandOpenMenu;
    }

    private sealed class SentinelState
    {
        public bool EnemyVoiceEnabled { get; set; }
        public bool EnemyChatEnabled { get; set; }
        public bool TalkToServerEnabled { get; set; }
    }

    private readonly Dictionary<ulong, SentinelState> _states = new();

    private ConVar? _svFullAlltalk;
    private bool _lastAlltalkState;
    private int _lastRealPlayerCount;
    private int _initializePlayersRetryCount;
    private bool _adminVoiceChannelEnabled;
    private bool _manualAlltalkOverrideEnabled;
    private bool _sharpMenuWarningLogged;
    private PluginConfig _pluginConfig = new();
    private string _pluginConfigPath = string.Empty;
    private readonly Dictionary<ulong, IMenu> _openSentinelMenus = new();

    public override string ModuleName => "Absynthium_AdminSentinel";
    public override string ModuleAuthor => "eVa>StrontiumDog (SourceMod), ported to CounterStrikeSharp";
    public override string ModuleVersion => PluginVersion;
    public override string ModuleDescription => "Lets admins monitor enemy voice and chat.";

    public FakeConVar<string> VersionConvar { get; } =
        new("sm_admin_sentinel_version", "AdminSentinel Version", PluginVersion,
            ConVarFlags.FCVAR_NOTIFY | ConVarFlags.FCVAR_REPLICATED);

    public FakeConVar<bool> StartupEnabledConvar { get; } =
        new("sv_admin_sentinel_startup",
            "When enabled, enemy chat monitoring is automatically on for joining admin",
            false,
            ConVarFlags.FCVAR_NONE);

    private bool StartupEnabled => StartupEnabledConvar.Value;

    public override void Load(bool hotReload)
    {
        LoadPluginConfig();
        RegisterFakeConVars(this);

        _svFullAlltalk = ConVar.Find("sv_full_alltalk");
        _lastAlltalkState = GetAlltalkValueSafe();
        _lastRealPlayerCount = GetRealPlayerCount();
        ApplyConfiguredFullAlltalkOnLoad();
        RegisterConfiguredCommands();

        RegisterEventHandler<CounterStrikeSharp.API.Modules.Events.EventPlayerChat>(OnPlayerChatEvent, HookMode.Post);
        RegisterEventHandler<EventPlayerConnectFull>(OnPlayerConnectFull);
        RegisterEventHandler<EventPlayerDisconnect>(OnPlayerDisconnect);
        RegisterEventHandler<EventRoundStart>(OnRoundStart, HookMode.Post);

        AddTimer(0.5f, PollAlltalkState, TimerFlags.REPEAT);
        AddTimer(1.0f, InitializeExistingPlayersSafely);
    }

    public override void Unload(bool hotReload)
    {
        foreach (var menu in _openSentinelMenus.Values.ToList())
        {
            try
            {
                menu.Exit();
            }
            catch
            {
                // Ignore menu cleanup failures on unload.
            }
        }
        _openSentinelMenus.Clear();
        _states.Clear();
    }

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        _ = EnsureSharpModMenuApi();
    }

    private void RegisterConfiguredCommands()
    {
        var commands = _pluginConfig.Commands;
        var registeredCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        RegisterConfiguredCommand(registeredCommands, commands.EnemyVoice, DefaultCommandEnemyVoice, "Toggles enemy voice monitoring", CommandEnemyVoice);
        RegisterConfiguredCommand(registeredCommands, commands.EnemyChat, DefaultCommandEnemyChat, "Toggles enemy chat monitoring", CommandEnemyChat);
        RegisterConfiguredCommand(registeredCommands, commands.TalkToServer, DefaultCommandTalkToServer, "Toggles talk to all players", CommandTalkToServer);
        RegisterConfiguredCommand(registeredCommands, commands.Alltalk, DefaultCommandAlltalk, "Toggles sv_full_alltalk", CommandToggleAlltalk);
        RegisterConfiguredCommand(registeredCommands, commands.AdminVoice, DefaultCommandAdminVoice, "Admin voice channel <0|1>", CommandAdminVoiceChannel);
        RegisterConfiguredCommand(registeredCommands, commands.OpenMenu, DefaultCommandOpenMenu, "Opens the AdminSentinel menu", CommandOpenSentinelMenu);
    }

    private void RegisterConfiguredCommand(
        HashSet<string> registeredCommands,
        string? configuredName,
        string fallbackName,
        string description,
        CommandInfo.CommandCallback callback)
    {
        var commandName = NormalizeCommandName(configuredName, fallbackName);
        if (!registeredCommands.Add(commandName))
        {
            Logger.LogWarning("Duplicate AdminSentinel command '{CommandName}' detected in config. Skipping duplicate registration.", commandName);
            return;
        }

        AddCommand(commandName, description, callback);
    }

    private void LoadPluginConfig()
    {
        try
        {
            _pluginConfigPath = ResolvePluginConfigPath();

            EnsureConfigFileExists(_pluginConfigPath);

            var fileContent = File.ReadAllText(_pluginConfigPath);
            var parsed = JsonSerializer.Deserialize<PluginConfig>(fileContent, PluginConfigReadJsonOptions);
            _pluginConfig = NormalizePluginConfig(parsed);

            // Keep config normalized and ensure newly added fields are materialized on disk.
            File.WriteAllText(_pluginConfigPath, JsonSerializer.Serialize(_pluginConfig, PluginConfigWriteJsonOptions));

            Logger.LogInformation("AdminSentinel config loaded from {ConfigPath} (debug={Debug}).",
                _pluginConfigPath,
                _pluginConfig.Debug);
        }
        catch (Exception ex)
        {
            _pluginConfig = new PluginConfig();
            Logger.LogWarning(ex, "Failed to load AdminSentinel config. Using defaults.");
        }
    }

    private void SavePluginConfig()
    {
        if (string.IsNullOrWhiteSpace(_pluginConfigPath))
        {
            return;
        }

        try
        {
            var normalized = NormalizePluginConfig(_pluginConfig);
            _pluginConfig = normalized;
            File.WriteAllText(_pluginConfigPath, JsonSerializer.Serialize(normalized, PluginConfigWriteJsonOptions));
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to persist AdminSentinel config to {ConfigPath}.", _pluginConfigPath);
        }
    }

    private string ResolvePluginConfigPath()
    {
        var moduleDirectory = Path.GetDirectoryName(ModulePath);
        var pluginDirectory = string.IsNullOrWhiteSpace(moduleDirectory) ? AppContext.BaseDirectory : moduleDirectory;
        var directories = ResolvePluginConfigDirectories(pluginDirectory);

        var preferredDirectory = directories.Count > 0 ? directories[0] : pluginDirectory;
        Directory.CreateDirectory(preferredDirectory);

        var preferredPath = Path.Combine(preferredDirectory, PluginConfigFileName);
        if (File.Exists(preferredPath))
        {
            return preferredPath;
        }

        var legacyPath = GetMostRecentExistingFilePath(
            directories
                .SelectMany(directory => SupportedPluginConfigFileNames.Select(fileName => Path.Combine(directory, fileName)))
                .Where(path => !string.Equals(path, preferredPath, StringComparison.OrdinalIgnoreCase)));

        if (!string.IsNullOrWhiteSpace(legacyPath))
        {
            if (TryMigrateConfigFile(legacyPath, preferredPath, out var migrationError))
            {
                Logger.LogInformation("Migrated AdminSentinel config from {LegacyPath} to {PreferredPath}.",
                    legacyPath,
                    preferredPath);
            }
            else
            {
                Logger.LogWarning("Failed to migrate legacy AdminSentinel config from {LegacyPath} to {PreferredPath}. Reason: {Reason}",
                    legacyPath,
                    preferredPath,
                    migrationError ?? "unknown error");
            }
        }

        return preferredPath;
    }

    private static List<string> ResolvePluginConfigDirectories(string pluginDirectory)
    {
        var directories = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddDirectory(string? directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                return;
            }

            try
            {
                var fullPath = Path.GetFullPath(directory);
                if (seen.Add(fullPath))
                {
                    directories.Add(fullPath);
                }
            }
            catch
            {
                // Ignore invalid path candidates.
            }
        }

        void AddConfigRoot(string? configRoot)
        {
            if (string.IsNullOrWhiteSpace(configRoot))
            {
                return;
            }

            AddDirectory(Path.Combine(configRoot, PrimaryPluginConfigDirectoryName));
        }

        if (!string.IsNullOrWhiteSpace(Server.GameDirectory))
        {
            AddConfigRoot(Path.Combine(Server.GameDirectory, "csgo", "addons", "counterstrikesharp", "configs", "plugins"));
        }

        try
        {
            var pluginDirectoryInfo = new DirectoryInfo(pluginDirectory);
            var pluginsDirectory = pluginDirectoryInfo.Parent;
            var cssRootDirectory = pluginsDirectory?.Parent;
            if (pluginsDirectory is not null &&
                cssRootDirectory is not null &&
                string.Equals(pluginsDirectory.Name, "plugins", StringComparison.OrdinalIgnoreCase))
            {
                AddConfigRoot(Path.Combine(cssRootDirectory.FullName, "configs", "plugins"));
            }
        }
        catch
        {
            // Ignore relative parsing failures and keep other candidates.
        }

        AddDirectory(pluginDirectory);
        AddDirectory(AppContext.BaseDirectory);

        if (directories.Count == 0)
        {
            directories.Add(AppContext.BaseDirectory);
        }

        return directories;
    }

    private static string? GetMostRecentExistingFilePath(IEnumerable<string> candidatePaths)
    {
        string? bestPath = null;
        var bestWriteTime = DateTime.MinValue;

        foreach (var candidatePath in candidatePaths)
        {
            if (!File.Exists(candidatePath))
            {
                continue;
            }

            DateTime writeTime;
            try
            {
                writeTime = File.GetLastWriteTimeUtc(candidatePath);
            }
            catch
            {
                writeTime = DateTime.MinValue;
            }

            if (bestPath is null || writeTime > bestWriteTime)
            {
                bestPath = candidatePath;
                bestWriteTime = writeTime;
            }
        }

        return bestPath;
    }

    private bool TryMigrateConfigFile(string sourcePath, string destinationPath, out string? error)
    {
        error = null;

        try
        {
            var sourceText = File.ReadAllText(sourcePath);
            var parsed = JsonSerializer.Deserialize<PluginConfig>(sourceText, PluginConfigReadJsonOptions);
            var normalized = NormalizePluginConfig(parsed);
            var normalizedJson = JsonSerializer.Serialize(normalized, PluginConfigWriteJsonOptions);

            File.WriteAllText(destinationPath, normalizedJson);
            return true;
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    private static PluginConfig NormalizePluginConfig(PluginConfig? config)
    {
        var normalized = config ?? new PluginConfig();
        normalized.Permissions ??= new PermissionConfig();
        normalized.Commands ??= new CommandConfig();
        normalized.AutoAlltalkMaxPlayers = Math.Max(0, normalized.AutoAlltalkMaxPlayers);

        normalized.Permissions.Root = NormalizePermission(normalized.Permissions.Root, DefaultPermRoot);
        normalized.Permissions.MenuOpen = NormalizePermission(normalized.Permissions.MenuOpen, string.Empty, allowEmpty: true);
        normalized.Permissions.EnemyMonitor = NormalizePermission(normalized.Permissions.EnemyMonitor, DefaultPermEnemyMonitor);
        normalized.Permissions.TalkToServer = NormalizePermission(normalized.Permissions.TalkToServer, DefaultPermTalkToServer);
        normalized.Permissions.Alltalk = NormalizePermission(normalized.Permissions.Alltalk, DefaultPermAlltalk);
        normalized.Permissions.AdminVoiceCommand = NormalizePermission(normalized.Permissions.AdminVoiceCommand, DefaultPermAdminVoiceCommand);
        normalized.Permissions.AdminVoiceAudience = NormalizePermission(normalized.Permissions.AdminVoiceAudience, DefaultPermAdminVoiceAudience);

        normalized.Commands.EnemyVoice = NormalizeCommandName(normalized.Commands.EnemyVoice, DefaultCommandEnemyVoice);
        normalized.Commands.EnemyChat = NormalizeCommandName(normalized.Commands.EnemyChat, DefaultCommandEnemyChat);
        normalized.Commands.TalkToServer = NormalizeCommandName(normalized.Commands.TalkToServer, DefaultCommandTalkToServer);
        normalized.Commands.Alltalk = NormalizeCommandName(normalized.Commands.Alltalk, DefaultCommandAlltalk);
        normalized.Commands.AdminVoice = NormalizeCommandName(normalized.Commands.AdminVoice, DefaultCommandAdminVoice);
        normalized.Commands.OpenMenu = NormalizeCommandName(normalized.Commands.OpenMenu, DefaultCommandOpenMenu);

        return normalized;
    }

    private static string NormalizePermission(string? value, string fallback, bool allowEmpty = false)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return allowEmpty ? string.Empty : fallback;
        }

        return value.Trim();
    }

    private static string NormalizeCommandName(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        var normalized = value.Trim();
        return normalized.Any(char.IsWhiteSpace) ? fallback : normalized;
    }

    private static void EnsureConfigFileExists(string configPath)
    {
        var directory = Path.GetDirectoryName(configPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (File.Exists(configPath))
        {
            return;
        }

        var defaultConfig = NormalizePluginConfig(new PluginConfig());
        File.WriteAllText(configPath, JsonSerializer.Serialize(defaultConfig, PluginConfigWriteJsonOptions));
    }

    private bool IsDebugEnabled()
    {
        return _pluginConfig.Debug;
    }

    private void LogDebug(string message, params object?[] args)
    {
        if (!IsDebugEnabled())
        {
            return;
        }

        Logger.LogInformation("[AdminSentinel:DEBUG] " + message, args);
    }

    private HookResult OnPlayerConnectFull(EventPlayerConnectFull @event, GameEventInfo info)
    {
        var player = @event.Userid;
        if (!IsRealPlayer(player))
        {
            return HookResult.Continue;
        }

        Server.NextFrame(() =>
        {
            InitializePlayer(player);
            EvaluateAndApplyAlltalkPolicy(announceThresholdCrossing: true);
        });
        return HookResult.Continue;
    }

    private HookResult OnPlayerDisconnect(EventPlayerDisconnect @event, GameEventInfo info)
    {
        var player = @event.Userid;
        if (IsRealPlayer(player))
        {
            var steamId = player!.SteamID;
            _states.Remove(steamId);
            if (_openSentinelMenus.Remove(steamId, out var menu))
            {
                try
                {
                    menu.Exit();
                }
                catch
                {
                    // Ignore menu cleanup failures on disconnect.
                }
            }
        }

        // Delay by one frame so player list reflects the disconnect.
        Server.NextFrame(() => EvaluateAndApplyAlltalkPolicy(announceThresholdCrossing: true));
        return HookResult.Continue;
    }

    private HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        // Delay a bit so the round-start chat line is not lost.
        AddTimer(1.0f, () =>
        {
            if (GetAlltalkValueSafe())
            {
                BroadcastLocalized("status.alltalk.round_reminder");
            }
        });

        return HookResult.Continue;
    }

    private void InitializeExistingPlayersSafely()
    {
        try
        {
            foreach (var player in Utilities.GetPlayers())
            {
                InitializePlayer(player);
            }

            _initializePlayersRetryCount = 0;
        }
        catch (NativeException ex) when (ex.Message.Contains("Global Variables not initialized yet", StringComparison.OrdinalIgnoreCase))
        {
            _initializePlayersRetryCount++;
            if (_initializePlayersRetryCount > 30)
            {
                Logger.LogError(ex, "Unable to initialize connected players after {RetryCount} retries.", _initializePlayersRetryCount);
                return;
            }

            AddTimer(1.0f, InitializeExistingPlayersSafely);
        }
    }

    private void InitializePlayer(CCSPlayerController? player)
    {
        if (!IsRealPlayer(player))
        {
            return;
        }

        var realPlayer = player!;
        var state = GetState(realPlayer);
        state.EnemyVoiceEnabled = false;
        state.EnemyChatEnabled = false;
        state.TalkToServerEnabled = false;

        // Reset any stale state on connect/hot-reload, then apply startup behavior if eligible.
        realPlayer.VoiceFlags = VoiceFlags.Normal;

        if (!StartupEnabled || !CanUseEnemyMonitor(realPlayer))
        {
            return;
        }

        state.EnemyChatEnabled = true;
        ApplyVoiceFlagsFromState(realPlayer, state);

        TellLocalized(realPlayer, "status.enemychat.enabled_startup");
    }

    private void CommandEnemyVoice(CCSPlayerController? caller, CommandInfo command)
    {
        if (!TryGetPlayerCaller(caller, command, out var player))
        {
            return;
        }

        ToggleEnemyVoice(player, command);
    }

    private void CommandEnemyChat(CCSPlayerController? caller, CommandInfo command)
    {
        if (!TryGetPlayerCaller(caller, command, out var player))
        {
            return;
        }

        ToggleEnemyChat(player, command);
    }

    private void CommandTalkToServer(CCSPlayerController? caller, CommandInfo command)
    {
        if (!TryGetPlayerCaller(caller, command, out var player))
        {
            return;
        }

        ToggleTalkToServer(player, command);
    }

    private void CommandToggleAlltalk(CCSPlayerController? caller, CommandInfo command)
    {
        ToggleAlltalk(caller, command);
    }

    private void CommandAdminVoiceChannel(CCSPlayerController? caller, CommandInfo command)
    {
        if (!TryGetPlayerCaller(caller, command, out var player))
        {
            return;
        }

        var stateText = command.ArgByIndex(1)?.Trim();
        if (string.IsNullOrWhiteSpace(stateText) || !int.TryParse(stateText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var state))
        {
            ReplyLocalized(caller, command, "error.admin_voice_usage");
            return;
        }

        SetAdminVoiceChannel(player, state == 1, command);
    }

    private void CommandOpenSentinelMenu(CCSPlayerController? caller, CommandInfo command)
    {
        if (!TryGetPlayerCaller(caller, command, out var player))
        {
            return;
        }

        if (!CanOpenSentinelMenu(player))
        {
            NoAccess(player, command);
            return;
        }

        ShowSentinelMenu(player);
    }

    private void ShowSentinelMenu(CCSPlayerController player, int? preferredSelectionIndex = null)
    {
        if (!EnsureSharpModMenuApi(player))
        {
            return;
        }

        try
        {
            TryCloseMenu(player);

            var menu = UniversalMenu.CreateMenu(player);
            menu.Title = TranslateFor(player, "menu.sentinel.title");
            menu.PlayerCanClose = true;
            _openSentinelMenus[player.SteamID] = menu;

            var canEnemyMonitor = CanUseEnemyMonitor(player);
            var canTalkToServer = HasTalkToServerAccess(player);
            var canAlltalk = HasAlltalkAccess(player);
            var canAdminVoice = HasAdminVoiceCommandAccess(player);
            var state = GetState(player);
            var itemIndex = 0;

            LogDebug("Opening menu for {Player} ({SteamId}) with permissions: enemyMonitor={EnemyMonitor}, talkToServer={TalkToServer}, alltalk={Alltalk}, adminVoice={AdminVoice}.",
                player.PlayerName,
                player.SteamID,
                canEnemyMonitor,
                canTalkToServer,
                canAlltalk,
                canAdminVoice);

            if (canEnemyMonitor)
            {
                AddMenuItem(menu,
                    itemIndex++,
                    BuildMenuToggleLine(player, "menu.sentinel.enemyvoice", state.EnemyVoiceEnabled),
                    item => ExecuteMenuActionAndRefresh(item, ply => ToggleEnemyVoice(ply, null)));

                AddMenuItem(menu,
                    itemIndex++,
                    BuildMenuToggleLine(player, "menu.sentinel.enemychat", state.EnemyChatEnabled),
                    item => ExecuteMenuActionAndRefresh(item, ply => ToggleEnemyChat(ply, null)));
            }

            if (canTalkToServer)
            {
                AddMenuItem(menu,
                    itemIndex++,
                    BuildMenuToggleLine(player, "menu.sentinel.talktoserver", state.TalkToServerEnabled),
                    item => ExecuteMenuActionAndRefresh(item, ply => ToggleTalkToServer(ply, null)));
            }

            if (canAlltalk)
            {
                AddMenuItem(menu,
                    itemIndex++,
                    BuildMenuToggleLine(player, "menu.sentinel.alltalk", GetAlltalkValueSafe()),
                    item => ExecuteMenuActionAndRefresh(item, ply => ToggleAlltalk(ply, null)));
            }

            if (canAdminVoice)
            {
                AddMenuItem(menu,
                    itemIndex++,
                    BuildMenuToggleLine(player, "menu.sentinel.adminvoice", _adminVoiceChannelEnabled),
                    item => ExecuteMenuActionAndRefresh(item, ply => SetAdminVoiceChannel(ply, !_adminVoiceChannelEnabled, null)));
            }

            if (preferredSelectionIndex.HasValue)
            {
                TrySetMenuSelectionIndex(menu, preferredSelectionIndex.Value);
            }

            menu.Display();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to open SharpModMenu menu for AdminSentinel.");
            ReplyLocalized(player, null, "error.menu_unavailable");
        }
    }

    private bool CanOpenSentinelMenu(CCSPlayerController player)
    {
        if (HasMenuOpenAccess(player))
        {
            return true;
        }

        return CanUseEnemyMonitor(player) ||
               HasTalkToServerAccess(player) ||
               HasAlltalkAccess(player) ||
               HasAdminVoiceCommandAccess(player);
    }

    private bool EnsureSharpModMenuApi(CCSPlayerController? notifyPlayer = null)
    {
        if (UniversalMenu.DefaultDriver != null)
        {
            return true;
        }

        if (!_sharpMenuWarningLogged)
        {
            _sharpMenuWarningLogged = true;
            var registeredDrivers = string.Join(", ", UniversalMenu.Drivers.Keys);
            Logger.LogWarning("No CSSUniversalMenuAPI default driver is available. shared/SharpModMenu alone does not register a driver. Load plugin SharpModMenu from plugins/SharpModMenu. Registered drivers: {Drivers}",
                string.IsNullOrWhiteSpace(registeredDrivers) ? "<none>" : registeredDrivers);
        }

        if (IsRealPlayer(notifyPlayer))
        {
            ReplyLocalized(notifyPlayer, null, "error.menu_unavailable");
        }

        return false;
    }

    private static void AddMenuItem(IMenu menu, int index, string title, Action<IMenuItem> onSelected)
    {
        var item = menu.CreateItem();
        item.Title = title;
        item.Enabled = true;
        item.Context = index;
        item.Selected += menuItem => onSelected(menuItem);
    }

    private void ExecuteMenuActionAndRefresh(IMenuItem selectedItem, Action<CCSPlayerController> action)
    {
        var player = selectedItem.Player;
        var selectedIndex = GetSelectedMenuIndex(selectedItem);

        action(player);
        Server.NextFrame(() =>
        {
            if (!IsRealPlayer(player))
            {
                return;
            }

            ShowSentinelMenu(player, selectedIndex);
        });
    }

    private static int? GetSelectedMenuIndex(IMenuItem selectedItem)
    {
        if (selectedItem.Context is int contextIndex && contextIndex >= 0)
        {
            return contextIndex;
        }

        var selectionProperty = selectedItem.Menu.GetType().GetProperty("SelectionIndex", BindingFlags.Public | BindingFlags.Instance);
        if (selectionProperty?.PropertyType != typeof(int) || !selectionProperty.CanRead)
        {
            return null;
        }

        try
        {
            var rawValue = selectionProperty.GetValue(selectedItem.Menu);
            return rawValue is int selectedIndex && selectedIndex >= 0 ? selectedIndex : null;
        }
        catch
        {
            return null;
        }
    }

    private static void TrySetMenuSelectionIndex(IMenu menu, int selectionIndex)
    {
        if (selectionIndex < 0)
        {
            return;
        }

        var selectionProperty = menu.GetType().GetProperty("SelectionIndex", BindingFlags.Public | BindingFlags.Instance);
        if (selectionProperty?.PropertyType != typeof(int) || !selectionProperty.CanWrite)
        {
            return;
        }

        try
        {
            selectionProperty.SetValue(menu, selectionIndex);
        }
        catch
        {
            // Ignore unsupported menu driver behavior.
        }
    }

    private void TryCloseMenu(CCSPlayerController player)
    {
        try
        {
            if (_openSentinelMenus.Remove(player.SteamID, out var menu))
            {
                menu.Exit();
            }
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Failed to close AdminSentinel menu session.");
        }
    }

    private string BuildMenuToggleLine(CCSPlayerController player, string labelKey, bool enabled)
    {
        var label = TranslateFor(player, labelKey);
        var state = TranslateFor(player, enabled ? "menu.common.on" : "menu.common.off");
        var stateColor = enabled ? "#5EEB74" : "#F16666";
        return $"{label}: <font color='{stateColor}'>{state}</font>";
    }

    private bool GetAlltalkValueSafe()
    {
        if (!HasAlltalkConVar())
        {
            return false;
        }

        try
        {
            return GetAlltalkValue();
        }
        catch (NativeException)
        {
            return false;
        }
    }

    private void ToggleEnemyVoice(CCSPlayerController player, CommandInfo? command)
    {
        LogActionStart("enemyvoice", player, command);

        if (!ShouldBypassPermissionForMenu(command) && !CanUseEnemyMonitor(player))
        {
            LogActionDenied("enemyvoice", player, command);
            NoAccess(player, command);
            return;
        }

        var state = GetState(player);
        state.EnemyVoiceEnabled = !state.EnemyVoiceEnabled;
        ApplyVoiceFlagsFromState(player, state);
        LogActionResult("enemyvoice", player, command, state.EnemyVoiceEnabled ? "enabled" : "disabled");
        ReplyToggleStatus(player, command, "command.enemyvoice", state.EnemyVoiceEnabled);
    }

    private void ToggleEnemyChat(CCSPlayerController player, CommandInfo? command)
    {
        LogActionStart("enemychat", player, command);

        if (!ShouldBypassPermissionForMenu(command) && !CanUseEnemyMonitor(player))
        {
            LogActionDenied("enemychat", player, command);
            NoAccess(player, command);
            return;
        }

        var state = GetState(player);
        state.EnemyChatEnabled = !state.EnemyChatEnabled;
        LogActionResult("enemychat", player, command, state.EnemyChatEnabled ? "enabled" : "disabled");
        ReplyToggleStatus(player, command, "command.enemychat", state.EnemyChatEnabled);
    }

    private void ToggleTalkToServer(CCSPlayerController player, CommandInfo? command)
    {
        LogActionStart("talktoserver", player, command);

        var allowed = ShouldBypassPermissionForMenu(command) || HasTalkToServerAccess(player);
        if (!allowed)
        {
            LogActionDenied("talktoserver", player, command);
            NoAccess(player, command);
            return;
        }

        var state = GetState(player);
        state.TalkToServerEnabled = !state.TalkToServerEnabled;
        ApplyVoiceFlagsFromState(player, state);
        LogActionResult("talktoserver", player, command, state.TalkToServerEnabled ? "enabled" : "disabled");
        ReplyToggleStatus(player, command, "command.talktoserver", state.TalkToServerEnabled);
    }

    private void ToggleAlltalk(CCSPlayerController? caller, CommandInfo? command)
    {
        LogActionStart("alltalk", caller, command);

        if (caller != null && !ShouldBypassPermissionForMenu(command) && !HasAlltalkAccess(caller))
        {
            LogActionDenied("alltalk", caller, command);
            NoAccess(caller, command);
            return;
        }

        if (!HasAlltalkConVar())
        {
            ReplyLocalized(caller, command, "error.alltalk_missing");
            return;
        }

        var newValue = !GetAlltalkValue();
        _pluginConfig.FullAlltalkEnabled = newValue;
        SavePluginConfig();
        SetAlltalkValue(newValue);
        _lastAlltalkState = newValue;
        _manualAlltalkOverrideEnabled = newValue;

        LogActionResult("alltalk", caller, command, newValue ? "enabled" : "disabled");
        ReplyToggleStatus(caller, command, "command.alltalk", newValue);

        if (newValue)
        {
            BroadcastLocalized("status.alltalk.on");
        }

        if (!newValue)
        {
            ReapplyEnemyVoiceAfterAlltalkOff();
        }
    }

    private void SetAdminVoiceChannel(CCSPlayerController player, bool enable, CommandInfo? command)
    {
        LogActionStart(enable ? "admin_voice_enable" : "admin_voice_disable", player, command);

        if (!ShouldBypassPermissionForMenu(command) && !HasAdminVoiceCommandAccess(player))
        {
            LogActionDenied(enable ? "admin_voice_enable" : "admin_voice_disable", player, command);
            NoAccess(player, command);
            return;
        }

        foreach (var target in Utilities.GetPlayers())
        {
            if (!IsRealPlayer(target))
            {
                continue;
            }

            if (ShouldHearAdminVoiceChannel(target))
            {
                if (enable)
                {
                    target.PrintToChat(PrefixMessage(target, TranslateFor(target, "command.admin_voice.notice", player.PlayerName)));
                }

                continue;
            }

            target.SetListenOverride(player, enable ? ListenOverride.Mute : ListenOverride.Default);
        }

        _adminVoiceChannelEnabled = enable;
        LogActionResult(enable ? "admin_voice_enable" : "admin_voice_disable", player, command, enable ? "enabled" : "disabled");
        ReplyToggleStatus(player, command, "command.admin_voice", enable);
    }

    private HookResult OnPlayerChatEvent(CounterStrikeSharp.API.Modules.Events.EventPlayerChat @event, GameEventInfo info)
    {
        var sender = Utilities.GetPlayerFromUserid(@event.Userid);
        if (!IsRealPlayer(sender))
        {
            return HookResult.Continue;
        }

        var realSender = sender!;
        var text = (@event.Text ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(text))
        {
            return HookResult.Continue;
        }

        if (@event.Teamonly)
        {
            if (text.StartsWith("@", StringComparison.Ordinal))
            {
                MaybeReportAlltalk(text);
                return HookResult.Continue;
            }

            MirrorTeamChat(realSender, text);
        }
        else
        {
            MirrorDeadGlobalChat(realSender, text);
        }

        MaybeReportAlltalk(text);
        return HookResult.Continue;
    }

    private void MirrorDeadGlobalChat(CCSPlayerController sender, string text)
    {
        if (sender.PawnIsAlive)
        {
            return;
        }

        foreach (var target in Utilities.GetPlayers())
        {
            if (!IsRealPlayer(target) || target == sender)
            {
                continue;
            }

            if (!CanReceiveEnemyChatMirror(target))
            {
                continue;
            }

            target.PrintToChat($"*DEAD* {sender.PlayerName}: {text}");
        }
    }

    private void MirrorTeamChat(CCSPlayerController sender, string text)
    {
        var senderTeam = sender.TeamNum;

        foreach (var target in Utilities.GetPlayers())
        {
            if (!IsRealPlayer(target))
            {
                continue;
            }

            if (target.TeamNum == senderTeam)
            {
                continue;
            }

            if (!CanReceiveEnemyChatMirror(target))
            {
                continue;
            }

            var prefix = sender.PawnIsAlive ? "(TEAM)" : "*DEAD*";
            target.PrintToChat($"{prefix} {sender.PlayerName}: {text}");
        }
    }

    private void MaybeReportAlltalk(string text)
    {
        if (!text.Equals("at", StringComparison.OrdinalIgnoreCase) &&
            !text.Equals("/at", StringComparison.OrdinalIgnoreCase) &&
            !text.Equals("alltalk", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!HasAlltalkConVar())
        {
            return;
        }

        var statusKey = GetAlltalkValue() ? "status.alltalk.on" : "status.alltalk.off";
        foreach (var player in Utilities.GetPlayers())
        {
            if (!IsRealPlayer(player))
            {
                continue;
            }

            player.PrintToChat(PrefixMessage(player, TranslateFor(player, statusKey)));
        }
    }

    private void PollAlltalkState()
    {
        if (!HasAlltalkConVar())
        {
            return;
        }

        bool current;
        try
        {
            current = GetAlltalkValue();
        }
        catch (NativeException ex) when (ex.Message.Contains("Global Variables not initialized yet", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (current == _lastAlltalkState)
        {
            return;
        }

        _lastAlltalkState = current;

        if (!current)
        {
            _manualAlltalkOverrideEnabled = false;
            ReapplyEnemyVoiceAfterAlltalkOff();
        }
    }

    private void ReapplyEnemyVoiceAfterAlltalkOff()
    {
        foreach (var player in Utilities.GetPlayers())
        {
            if (!IsRealPlayer(player))
            {
                continue;
            }

            if (!CanUseEnemyMonitor(player))
            {
                continue;
            }

            var state = GetState(player);
            if (!state.EnemyVoiceEnabled)
            {
                continue;
            }

            ApplyVoiceFlagsFromState(player, state);
            TellLocalized(player, "status.enemyvoice.reenabled");
        }
    }

    private void ApplyVoiceFlagsFromState(CCSPlayerController player, SentinelState state)
    {
        var flags = VoiceFlags.Normal;

        if (state.EnemyVoiceEnabled)
        {
            flags |= VoiceFlags.ListenAll;
        }

        if (state.TalkToServerEnabled)
        {
            flags |= VoiceFlags.All;
        }

        player.VoiceFlags = flags;
    }

    private bool CanReceiveEnemyChatMirror(CCSPlayerController player)
    {
        if (!CanUseEnemyMonitor(player))
        {
            return false;
        }

        return GetState(player).EnemyChatEnabled;
    }

    private bool ShouldHearAdminVoiceChannel(CCSPlayerController target)
    {
        return HasPermission(target, _pluginConfig.Permissions.AdminVoiceAudience);
    }

    private bool CanUseEnemyMonitor(CCSPlayerController player)
    {
        return HasPermission(player, _pluginConfig.Permissions.EnemyMonitor);
    }

    private bool HasTalkToServerAccess(CCSPlayerController player)
    {
        return HasPermission(player, _pluginConfig.Permissions.TalkToServer);
    }

    private bool HasAlltalkAccess(CCSPlayerController player)
    {
        return HasPermission(player, _pluginConfig.Permissions.Alltalk);
    }

    private bool HasAdminVoiceCommandAccess(CCSPlayerController player)
    {
        return HasPermission(player, _pluginConfig.Permissions.AdminVoiceCommand);
    }

    private bool HasMenuOpenAccess(CCSPlayerController player)
    {
        return !string.IsNullOrWhiteSpace(_pluginConfig.Permissions.MenuOpen) &&
               HasPermission(player, _pluginConfig.Permissions.MenuOpen);
    }

    private bool HasPermission(CCSPlayerController player, string permission)
    {
        if (string.IsNullOrWhiteSpace(permission))
        {
            return TryHasPermission(player, _pluginConfig.Permissions.Root);
        }

        return TryHasPermission(player, _pluginConfig.Permissions.Root) || TryHasPermission(player, permission);
    }

    private static bool TryHasPermission(CCSPlayerController player, string permission)
    {
        try
        {
            if (AdminManager.PlayerHasPermissions(player, permission))
            {
                return true;
            }
        }
        catch
        {
            // Fallback to SteamID check.
        }

        try
        {
            return TryHasPermissionBySteamId(player.SteamID, permission);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryHasPermissionBySteamId(ulong steamId64, string permission)
    {
        if (SteamIdRuntimeType == null || PlayerHasPermissionsBySteamIdMethod == null)
        {
            return false;
        }

        var steamIdValue = CreateSteamIdValue(steamId64);
        if (steamIdValue == null)
        {
            return false;
        }

        var invocationResult = PlayerHasPermissionsBySteamIdMethod.Invoke(null, new object?[] { steamIdValue, new[] { permission } });
        return invocationResult is bool value && value;
    }

    private static object? CreateSteamIdValue(ulong steamId64)
    {
        if (SteamIdRuntimeType == null)
        {
            return null;
        }

        try
        {
            if (SteamIdCtorUlong != null)
            {
                return SteamIdCtorUlong.Invoke(new object[] { steamId64 });
            }

            if (SteamIdCtorLong != null)
            {
                return SteamIdCtorLong.Invoke(new object[] { unchecked((long)steamId64) });
            }

            if (SteamIdCtorString != null)
            {
                return SteamIdCtorString.Invoke(new object[] { steamId64.ToString(CultureInfo.InvariantCulture) });
            }

            if (SteamIdParseMethod != null)
            {
                return SteamIdParseMethod.Invoke(null, new object?[] { steamId64.ToString(CultureInfo.InvariantCulture) });
            }
        }
        catch
        {
            // Ignore reflection errors and fallback to no SteamID object.
        }

        return null;
    }

    private bool ShouldBypassPermissionForMenu(CommandInfo? command)
    {
        return command == null && _pluginConfig.AllowMenuPermissionBypass;
    }

    private static string GetInvocationSource(CommandInfo? command)
    {
        return command == null ? "menu" : "command";
    }

    private void LogActionStart(string action, CCSPlayerController? caller, CommandInfo? command)
    {
        if (!IsDebugEnabled() || !IsRealPlayer(caller))
        {
            return;
        }

        LogDebug("Action {Action} requested by {Player} ({SteamId}) via {Source}.",
            action,
            caller!.PlayerName,
            caller.SteamID,
            GetInvocationSource(command));
    }

    private void LogActionDenied(string action, CCSPlayerController? caller, CommandInfo? command)
    {
        if (!IsDebugEnabled() || !IsRealPlayer(caller))
        {
            return;
        }

        LogDebug("Action {Action} denied for {Player} ({SteamId}) via {Source}. Permissions => root:{Root}, enemyMonitor:{EnemyMonitor}, talkToServer:{TalkToServer}, alltalk:{Alltalk}, adminVoiceCommand:{AdminVoiceCommand}, menuBypass:{Bypass}.",
            action,
            caller!.PlayerName,
            caller.SteamID,
            HasPermissionRaw(caller, _pluginConfig.Permissions.Root),
            HasPermissionRaw(caller, _pluginConfig.Permissions.EnemyMonitor),
            HasPermissionRaw(caller, _pluginConfig.Permissions.TalkToServer),
            HasPermissionRaw(caller, _pluginConfig.Permissions.Alltalk),
            HasPermissionRaw(caller, _pluginConfig.Permissions.AdminVoiceCommand),
            ShouldBypassPermissionForMenu(command));
    }

    private void LogActionResult(string action, CCSPlayerController? caller, CommandInfo? command, string result)
    {
        if (!IsDebugEnabled() || !IsRealPlayer(caller))
        {
            return;
        }

        LogDebug("Action {Action} executed by {Player} ({SteamId}) via {Source}: {Result}.",
            action,
            caller!.PlayerName,
            caller.SteamID,
            GetInvocationSource(command),
            result);
    }

    private bool HasPermissionRaw(CCSPlayerController player, string permission)
    {
        return TryHasPermission(player, permission);
    }

    private SentinelState GetState(CCSPlayerController player)
    {
        var key = player.SteamID;
        if (!_states.TryGetValue(key, out var state))
        {
            state = new SentinelState();
            _states[key] = state;
        }

        return state;
    }

    private bool GetAlltalkValue()
    {
        return _svFullAlltalk != null && _svFullAlltalk.GetPrimitiveValue<bool>();
    }

    private void SetAlltalkValue(bool value)
    {
        if (_svFullAlltalk != null)
        {
            _svFullAlltalk.SetValue(value);
        }
    }

    private bool HasAlltalkConVar()
    {
        return _svFullAlltalk != null;
    }

    private int GetRealPlayerCount()
    {
        try
        {
            var count = 0;
            foreach (var player in Utilities.GetPlayers())
            {
                if (IsRealPlayer(player))
                {
                    count++;
                }
            }

            return count;
        }
        catch (NativeException ex) when (ex.Message.Contains("Global Variables not initialized yet", StringComparison.OrdinalIgnoreCase))
        {
            // Can happen during plugin load very early in map lifecycle.
            return _lastRealPlayerCount;
        }
    }

    private bool GetConfiguredAlltalkValue(int realPlayerCount)
    {
        var autoMaxPlayers = Math.Max(0, _pluginConfig.AutoAlltalkMaxPlayers);
        if (autoMaxPlayers <= 0)
        {
            return _pluginConfig.FullAlltalkEnabled;
        }

        return realPlayerCount <= autoMaxPlayers;
    }

    private void EvaluateAndApplyAlltalkPolicy(bool announceThresholdCrossing)
    {
        if (!HasAlltalkConVar())
        {
            return;
        }

        var realPlayerCount = GetRealPlayerCount();
        var autoMaxPlayers = Math.Max(0, _pluginConfig.AutoAlltalkMaxPlayers);
        var crossedUp = autoMaxPlayers > 0 && _lastRealPlayerCount <= autoMaxPlayers && realPlayerCount > autoMaxPlayers;
        var crossedDown = autoMaxPlayers > 0 && _lastRealPlayerCount > autoMaxPlayers && realPlayerCount <= autoMaxPlayers;
        var shouldApplyPolicy = !_manualAlltalkOverrideEnabled && autoMaxPlayers > 0 && (crossedUp || crossedDown);

        try
        {
            if (shouldApplyPolicy)
            {
                var configuredValue = GetConfiguredAlltalkValue(realPlayerCount);
                var currentValue = GetAlltalkValue();
                if (currentValue != configuredValue)
                {
                    SetAlltalkValue(configuredValue);
                    _lastAlltalkState = GetAlltalkValueSafe();

                    if (!configuredValue)
                    {
                        ReapplyEnemyVoiceAfterAlltalkOff();
                    }
                }
            }

            if (announceThresholdCrossing && autoMaxPlayers > 0 && !_manualAlltalkOverrideEnabled)
            {
                if (crossedUp)
                {
                    BroadcastLocalized("status.alltalk.auto_disabled", realPlayerCount, autoMaxPlayers);
                }
                else if (crossedDown)
                {
                    BroadcastLocalized("status.alltalk.auto_enabled", realPlayerCount, autoMaxPlayers);
                }
            }

            _lastRealPlayerCount = realPlayerCount;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to evaluate and apply alltalk policy.");
        }
    }

    private void ApplyConfiguredFullAlltalkOnLoad()
    {
        if (_svFullAlltalk == null)
        {
            return;
        }

        var targetValue = GetConfiguredAlltalkValue(_lastRealPlayerCount);

        bool currentValue;
        try
        {
            currentValue = GetAlltalkValue();
        }
        catch
        {
            return;
        }

        if (currentValue == targetValue)
        {
            return;
        }

        try
        {
            SetAlltalkValue(targetValue);
            _lastAlltalkState = GetAlltalkValueSafe();
            Logger.LogInformation("Applied configured sv_full_alltalk on load (value={Value}).", targetValue);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to apply configured sv_full_alltalk on plugin load.");
        }
    }

    private string Translate(string key, params object[] args)
    {
        return Localizer[key, args].Value;
    }

    private string TranslateFor(CCSPlayerController? player, string key, params object[] args)
    {
        if (IsRealPlayer(player))
        {
            return Localizer.ForPlayer(player!, key, args);
        }

        return Translate(key, args);
    }

    private string GetPrefix(CCSPlayerController? player = null)
    {
        return TranslateFor(player, "common.prefix");
    }

    private string PrefixMessage(CCSPlayerController? player, string message)
    {
        return $"{GetPrefix(player)} {message}";
    }

    private void Tell(CCSPlayerController player, string message)
    {
        player.PrintToChat(PrefixMessage(player, message));
    }

    private void TellLocalized(CCSPlayerController player, string key, params object[] args)
    {
        Tell(player, TranslateFor(player, key, args));
    }

    private void BroadcastLocalized(string key, params object[] args)
    {
        foreach (var player in Utilities.GetPlayers())
        {
            if (!IsRealPlayer(player))
            {
                continue;
            }

            TellLocalized(player, key, args);
        }
    }

    private string GetExecutorName(CCSPlayerController? caller)
    {
        return IsRealPlayer(caller) ? caller!.PlayerName : Translate("common.executor.console");
    }

    private void NoAccess(CCSPlayerController? caller, CommandInfo? command)
    {
        if (IsRealPlayer(caller))
        {
            LogDebug("NoAccess for {Player} ({SteamId}) via {Source}.",
                caller!.PlayerName,
                caller.SteamID,
                GetInvocationSource(command));
        }

        var message = PrefixMessage(caller, TranslateFor(caller, "error.no_access"));

        if (IsRealPlayer(caller))
        {
            caller!.PrintToChat(message);
            return;
        }

        command?.ReplyToCommand(message);
    }

    private void ReplyLocalized(CCSPlayerController? caller, CommandInfo? command, string key, params object[] args)
    {
        var message = TranslateFor(caller, key, args);

        if (IsRealPlayer(caller))
        {
            Tell(caller!, message);
            return;
        }

        command?.ReplyToCommand(PrefixMessage(caller, message));
    }

    private void ReplyToggleStatus(CCSPlayerController? caller, CommandInfo? command, string keyPrefix, bool enabled)
    {
        var key = enabled ? $"{keyPrefix}.enabled" : $"{keyPrefix}.disabled";
        ReplyLocalized(caller, command, key, GetExecutorName(caller));
    }

    private bool TryGetPlayerCaller(CCSPlayerController? caller, CommandInfo command, out CCSPlayerController player)
    {
        if (!IsRealPlayer(caller))
        {
            command.ReplyToCommand(PrefixMessage(caller, TranslateFor(caller, "error.only_ingame")));
            player = null!;
            return false;
        }

        player = caller!;
        return true;
    }

    private static bool IsRealPlayer(CCSPlayerController? player)
    {
        return player is { IsValid: true } && !player.IsBot && !player.IsHLTV;
    }
}

