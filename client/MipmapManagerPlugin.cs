using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MipmapManager
{
    [BepInPlugin("com.merkabanine.mipmapmanager", "Mipmap Manager", Version)]
    public class MipmapManagerPlugin : BaseUnityPlugin
    {
        public const string Version = "2.1.2";

        // Map location ids as used by Tarkov, with friendly names for the F12 menu.
        private static readonly KeyValuePair<string, string>[] Maps =
        {
            new KeyValuePair<string, string>("bigmap", "Customs"),
            new KeyValuePair<string, string>("factory4_day", "Factory (Day)"),
            new KeyValuePair<string, string>("factory4_night", "Factory (Night)"),
            new KeyValuePair<string, string>("Interchange", "Interchange"),
            new KeyValuePair<string, string>("laboratory", "The Lab"),
            new KeyValuePair<string, string>("Lighthouse", "Lighthouse"),
            new KeyValuePair<string, string>("RezervBase", "Reserve"),
            new KeyValuePair<string, string>("Sandbox", "Ground Zero"),
            new KeyValuePair<string, string>("Sandbox_high", "Ground Zero (21+)"),
            new KeyValuePair<string, string>("Shoreline", "Shoreline"),
            new KeyValuePair<string, string>("TarkovStreets", "Streets of Tarkov"),
            new KeyValuePair<string, string>("Woods", "Woods"),
            new KeyValuePair<string, string>("hideout", "Hideout"),
        };

        private static readonly string[] IconNames =
            { "Default", "Alert", "Note", "Quest", "Achievement", "EntryPoint", "Hideout", "Mail", "Friend", "RagFair" };

        // 1. Mipmap Streaming
        private ConfigEntry<int> _memoryBudgetMB;
        private ConfigEntry<int> _maxLevelReduction;
        private ConfigEntry<bool> _logBudgetResets;

        // 2. Auto Budget
        private ConfigEntry<bool> _autoBudget;
        private ConfigEntry<int> _autoHeadroomMB;
        private ConfigEntry<int> _autoMinMB;
        private ConfigEntry<int> _autoMaxMB;

        // 3. Per-Map Budgets
        private ConfigEntry<bool> _usePerMap;
        private readonly Dictionary<string, ConfigEntry<int>> _mapBudgets = new Dictionary<string, ConfigEntry<int>>(StringComparer.OrdinalIgnoreCase);

        // 4. Performance Overlay
        private ConfigEntry<bool> _showOverlay;
        private ConfigEntry<KeyboardShortcut> _toggleOverlayHotkey;
        private ConfigEntry<KeyboardShortcut> _compactHotkey;
        private ConfigEntry<bool> _compactMode;
        private ConfigEntry<int> _overlayX;
        private ConfigEntry<int> _overlayY;
        private ConfigEntry<float> _overlayScale;
        private ConfigEntry<string> _overlayIcon;
        private ConfigEntry<int> _graphSeconds;
        private ConfigEntry<bool> _overlayStreamingLines;
        private ConfigEntry<bool> _alertIcon;
        private ConfigEntry<bool> _overlaySounds;
        private ConfigEntry<string> _openSound;
        private ConfigEntry<string> _closeSound;
        private ConfigEntry<int> _alertFreeMB;

        // 5. Streaming Health (read-only live readout in F12)
        private ConfigEntry<string> _healthReadout;

        // 6. Raid Summary
        private ConfigEntry<bool> _raidSummary;

        // 7. Debug
        private ConfigEntry<bool> _stutterLogger;
        private ConfigEntry<float> _stutterMultiplier;
        private ConfigEntry<int> _stutterMinMs;
        private ConfigEntry<bool> _logToastLayout;

        // Runtime
        private VramMonitor _vram;
        private readonly FrameStats _frames = new FrameStats();
        private FrameGraph _graph;
        private ToastOverlay _overlay;
        private StutterLogger _stutters;

        private const float SampleInterval = 0.5f;
        private float _sampleTimer;
        private float _slowTimer;
        private float _autoTimer;
        private float _styleTimer;
        private float _styleSearchElapsed;

        private float _appliedBudget;
        private string _budgetSource = "Global";
        private string _autoState = "Waiting for VRAM data";
        private int _resetCount;
        private string _lastReset = "None";

        // Raid tracking (all via reflection so the plugin survives game updates)
        private Type _gameWorldType;
        private PropertyInfo _singletonInstantiated;
        private PropertyInfo _singletonInstance;
        private PropertyInfo _locationIdProp;
        private FieldInfo _mainPlayerField;
        private bool _inRaid;
        private bool _raidCounting;
        private string _currentMap = "";
        private float _raidPeakSystemVram;
        private float _raidPeakGameVram;
        private int _raidStutters;

        private readonly StringBuilder _top = new StringBuilder(128);
        private readonly StringBuilder _bottom = new StringBuilder(256);
        private string _healthText = "Open a raid to see live stats.";
        private float _healthTextTime = -10f;

        private void Awake()
        {
            BindConfig();
            UiSounds.Log = Logger;

            _vram = new VramMonitor();
            _vram.Start();
            if (_vram.LastError != null)
                Logger.LogWarning("[MipmapManager] VRAM monitor: " + _vram.LastError);

            _graph = new FrameGraph(Mathf.Max(4, (int)(_graphSeconds.Value / SampleInterval)));
            _overlay = new ToastOverlay(Logger);
            try
            {
                BuildOverlay();
            }
            catch (Exception ex)
            {
                Logger.LogError("[MipmapManager] Overlay failed to build: " + ex);
            }

            _stutters = new StutterLogger(Path.Combine(Paths.BepInExRootPath, "MipmapManager_stutters.csv"));

            ResolveGameTypes();

            _appliedBudget = ResolveBaseBudget();
            SceneManager.sceneLoaded += OnSceneLoaded;
            ApplyMipSettings();
            string launched = "Mipmap Manager v" + Version + " launched successfully. GPU: " +
                              _vram.AdapterName + ", " + _vram.TotalMb.ToString("F0") + " MB.";
            Logger.LogMessage("[MipmapManager] " + launched);
        }

        private void BindConfig()
        {
            const string s1 = "1. Mipmap Streaming";
            _memoryBudgetMB = Config.Bind(s1, "Memory Budget (MB)", 3891, new ConfigDescription(
                "Texture streaming budget used in menus, and on maps when per-map budgets are off. Auto budget starts from this value.",
                new AcceptableValueRange<int>(1024, 8192), new ConfigurationManagerAttributes { Order = 3 }));
            _maxLevelReduction = Config.Bind(s1, "Max Level Reduction", 3, new ConfigDescription(
                "Maximum mip levels Unity can drop when the budget fills up.",
                new AcceptableValueRange<int>(1, 4), new ConfigurationManagerAttributes { Order = 2 }));
            _logBudgetResets = Config.Bind(s1, "Log Budget Resets", false, new ConfigDescription(
                "Debug only, off by default. Writes a line to the BepInEx log each time Tarkov resets the budget. The reset is always fixed either way.",
                null, new ConfigurationManagerAttributes { Order = 1 }));

            const string s2 = "2. Auto Budget";
            _autoBudget = Config.Bind(s2, "Enable Auto Budget", true, new ConfigDescription(
                "Raises or lowers the streaming budget live to keep total GPU memory (all apps, as in Task Manager) just under your card's size.",
                null, new ConfigurationManagerAttributes { Order = 4 }));
            _autoHeadroomMB = Config.Bind(s2, "VRAM Headroom (MB)", 500, new ConfigDescription(
                "How much VRAM to keep free. Total usage target = card VRAM minus this.",
                new AcceptableValueRange<int>(200, 2048), new ConfigurationManagerAttributes { Order = 3 }));
            _autoMinMB = Config.Bind(s2, "Minimum Budget (MB)", 1536, new ConfigDescription(
                "Auto budget never goes below this.",
                new AcceptableValueRange<int>(1024, 8192), new ConfigurationManagerAttributes { Order = 2 }));
            _autoMaxMB = Config.Bind(s2, "Maximum Budget (MB)", 6144, new ConfigDescription(
                "Auto budget never goes above this.",
                new AcceptableValueRange<int>(1024, 16384), new ConfigurationManagerAttributes { Order = 1 }));

            const string s3 = "3. Per-Map Budgets";
            _usePerMap = Config.Bind(s3, "Use Per-Map Budgets", false, new ConfigDescription(
                "Off by default. Turn on to set each map's budget by hand with the sliders below (auto budget starts from it). Menus use the global Memory Budget.",
                null, new ConfigurationManagerAttributes { Order = 100 }));
            int order = 99;
            foreach (var map in Maps)
            {
                _mapBudgets[map.Key] = Config.Bind(s3, map.Value + " (MB)", 3891, new ConfigDescription(
                    "Streaming budget for " + map.Value + ".",
                    new AcceptableValueRange<int>(1024, 8192), new ConfigurationManagerAttributes { Order = order-- }));
            }

            const string s4 = "4. Performance Overlay";
            _showOverlay = Config.Bind(s4, "Show Performance Overlay", true, new ConfigDescription(
                "Shows the toast-style overlay in the top left.", null, new ConfigurationManagerAttributes { Order = 8 }));
            _toggleOverlayHotkey = Config.Bind(s4, "Toggle Overlay Hotkey", new KeyboardShortcut(KeyCode.F9), new ConfigDescription(
                "Slides the overlay in or out.", null, new ConfigurationManagerAttributes { Order = 7 }));
            _compactHotkey = Config.Bind(s4, "Compact Toggle Hotkey", new KeyboardShortcut(KeyCode.F9, KeyCode.LeftControl), new ConfigDescription(
                "Switches between the full overlay and a single FPS strip.", null, new ConfigurationManagerAttributes { Order = 7 }));
            _compactMode = Config.Bind(s4, "Compact Strip", false, new ConfigDescription(
                "Show only the FPS line. The icon still turns red on VRAM alerts.", null, new ConfigurationManagerAttributes { Order = 7 }));
            _overlayX = Config.Bind(s4, "Position X", 15, new ConfigDescription(
                "Distance from the left edge (at 1080p scale).", new AcceptableValueRange<int>(0, 1800), new ConfigurationManagerAttributes { Order = 6 }));
            _overlayY = Config.Bind(s4, "Position Y", 15, new ConfigDescription(
                "Distance from the top edge (at 1080p scale).", new AcceptableValueRange<int>(0, 1000), new ConfigurationManagerAttributes { Order = 5 }));
            _overlayScale = Config.Bind(s4, "Scale", 1f, new ConfigDescription(
                "Overall overlay size.", new AcceptableValueRange<float>(0.5f, 2f), new ConfigurationManagerAttributes { Order = 4 }));
            _overlayIcon = Config.Bind(s4, "Icon", "Default", new ConfigDescription(
                "Which of Tarkov's notification icons the overlay uses.", new AcceptableValueList<string>(IconNames), new ConfigurationManagerAttributes { Order = 3 }));
            _graphSeconds = Config.Bind(s4, "Graph Length (Seconds)", 30, new ConfigDescription(
                "How much history the FPS graph shows. It updates twice a second. Takes effect after restart.",
                new AcceptableValueRange<int>(10, 120), new ConfigurationManagerAttributes { Order = 2 }));
            _overlaySounds = Config.Bind(s4, "Play Sounds", true, new ConfigDescription(
                "Plays a Tarkov UI sound when the overlay slides in and out.", null, new ConfigurationManagerAttributes { Order = -2 }));
            _openSound = Config.Bind(s4, "Slide In Sound", "MenuInspectorWindowOpen", new ConfigDescription(
                "Tarkov UI sound played when the overlay slides in.", new AcceptableValueList<string>(UiSounds.Names), new ConfigurationManagerAttributes { Order = -3 }));
            _closeSound = Config.Bind(s4, "Slide Out Sound", "MenuInspectorWindowClose", new ConfigDescription(
                "Tarkov UI sound played when the overlay slides out.", new AcceptableValueList<string>(UiSounds.Names), new ConfigurationManagerAttributes { Order = -4 }));
            _alertIcon = Config.Bind(s4, "Red Alert Icon", true, new ConfigDescription(
                "Switches the icon to Tarkov's red Alert icon while VRAM is nearly full, the budget is dropping a lot of texture detail, or a big stutter just happened.",
                null, new ConfigurationManagerAttributes { Order = 0 }));
            _alertFreeMB = Config.Bind(s4, "Alert When VRAM Free Below (MB)", 300, new ConfigDescription(
                "The icon turns red when less than this much VRAM is left on the card.",
                new AcceptableValueRange<int>(50, 2048), new ConfigurationManagerAttributes { Order = -1 }));
            _overlayStreamingLines = Config.Bind(s4, "Show Streaming Health In Overlay", false, new ConfigDescription(
                "Adds texture streaming health lines under the VRAM lines.", null, new ConfigurationManagerAttributes { Order = 1 }));

            _healthReadout = Config.Bind("5. Streaming Health", "Live Stats", "", new ConfigDescription(
                "Live texture streaming and VRAM stats. Read-only.", null,
                new ConfigurationManagerAttributes { CustomDrawer = DrawHealth, HideDefaultButton = true, ReadOnly = true, HideSettingName = true }));

            _raidSummary = Config.Bind("6. Raid Summary", "Show Raid Summary", true,
                "After each raid, shows a Tarkov notification with average FPS, 1% low, peak VRAM and stutters.");

            const string s7 = "7. Debug";
            _stutterLogger = Config.Bind(s7, "Enable Stutter Logger", false, new ConfigDescription(
                "Writes every big frame spike to BepInEx\\MipmapManager_stutters.csv with map, VRAM and whether garbage collection ran. Off by default.",
                null, new ConfigurationManagerAttributes { Order = 4 }));
            _stutterMultiplier = Config.Bind(s7, "Stutter Threshold (x average)", 2.5f, new ConfigDescription(
                "A frame counts as a stutter when it takes this many times longer than the recent average.",
                new AcceptableValueRange<float>(1.5f, 6f), new ConfigurationManagerAttributes { Order = 3 }));
            _stutterMinMs = Config.Bind(s7, "Stutter Minimum (ms)", 30, new ConfigDescription(
                "Frames faster than this are never counted as stutters.",
                new AcceptableValueRange<int>(10, 200), new ConfigurationManagerAttributes { Order = 2 }));
            _logToastLayout = Config.Bind(s7, "Log Toast Layout", false, new ConfigDescription(
                "Writes the layout of Tarkov's toast to the log at startup. Only useful for styling the overlay.",
                null, new ConfigurationManagerAttributes { Order = 1, IsAdvanced = true }));

            _memoryBudgetMB.SettingChanged += (_, __) => OnBaseBudgetChanged();
            _usePerMap.SettingChanged += (_, __) => OnBaseBudgetChanged();
            foreach (var e in _mapBudgets.Values) e.SettingChanged += (_, __) => OnBaseBudgetChanged();
            _autoBudget.SettingChanged += (_, __) => OnBaseBudgetChanged();
            _maxLevelReduction.SettingChanged += (_, __) => ApplyMipSettings();
            _showOverlay.SettingChanged += (_, __) =>
            {
                _overlay?.SetVisible(_showOverlay.Value);
                if (_overlaySounds.Value && _overlay != null && _overlay.IsStyled)
                    UiSounds.Play(_showOverlay.Value ? _openSound.Value : _closeSound.Value);
            };
            _overlayX.SettingChanged += (_, __) => ApplyOverlayPlacement();
            _overlayY.SettingChanged += (_, __) => ApplyOverlayPlacement();
            _overlayScale.SettingChanged += (_, __) => ApplyOverlayPlacement();
            _compactMode.SettingChanged += (_, __) =>
            {
                _overlay?.SetCompact(_compactMode.Value);
                if (_overlaySounds.Value && _overlay != null && _overlay.IsStyled && _overlay.IsOnScreen)
                    UiSounds.Play(_openSound.Value);
            };
            _overlayIcon.SettingChanged += (_, __) => _overlay?.SetIcon(_overlayIcon.Value);
            _stutterLogger.SettingChanged += (_, __) => { if (!_stutterLogger.Value) _stutters?.Flush(); };
        }

        private void OnDestroy()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            _stutters?.Dispose();
            _vram?.Dispose();
            _overlay?.Destroy();
            _graph?.Destroy();
        }

        #region Budget

        private float ResolveBaseBudget()
        {
            if (_inRaid && _usePerMap.Value && !string.IsNullOrEmpty(_currentMap) &&
                _mapBudgets.TryGetValue(_currentMap, out var entry))
            {
                _budgetSource = MapName(_currentMap);
                return entry.Value;
            }
            _budgetSource = _inRaid && !string.IsNullOrEmpty(_currentMap) ? "Global (" + MapName(_currentMap) + ")" : "Global";
            return _memoryBudgetMB.Value;
        }

        private void OnBaseBudgetChanged()
        {
            _appliedBudget = ResolveBaseBudget();
            _autoTimer = 0f;
            ApplyMipSettings();
        }

        private void ApplyMipSettings()
        {
            QualitySettings.streamingMipmapsActive = true;
            QualitySettings.streamingMipmapsMemoryBudget = _appliedBudget;
            QualitySettings.streamingMipmapsMaxLevelReduction = _maxLevelReduction.Value;
            QualitySettings.streamingMipmapsRenderersPerFrame = 512;
            QualitySettings.streamingMipmapsMaxFileIORequests = 1024;
        }

        private void EnforceBudgetLock()
        {
            bool budgetChanged = Mathf.Abs(QualitySettings.streamingMipmapsMemoryBudget - _appliedBudget) > 1f;
            if (!QualitySettings.streamingMipmapsActive || budgetChanged ||
                QualitySettings.streamingMipmapsMaxLevelReduction != _maxLevelReduction.Value)
            {
                if (budgetChanged)
                {
                    _resetCount++;
                    _lastReset = QualitySettings.streamingMipmapsMemoryBudget.ToString("F0") + " MB at " +
                                 DateTime.Now.ToString("HH:mm:ss") + (_inRaid ? " on " + MapName(_currentMap) : " in menu");
                    if (_logBudgetResets.Value)
                        Logger.LogInfo("[MipmapManager] Tarkov reset the budget to " + _lastReset + ". Restored " + _appliedBudget.ToString("F0") + " MB.");
                }
                ApplyMipSettings();
            }
        }

        /// <summary>
        /// Every 3 seconds: compare total GPU memory against the target and nudge the budget.
        /// Small steps and a dead zone avoid see-sawing, since textures take a moment to stream in or out.
        /// </summary>
        private void AutoAdjustBudget()
        {
            if (!_autoBudget.Value)
            {
                _autoState = "Off";
                return;
            }

            bool useSystem = _vram.HasSystem;
            if (!useSystem && !_vram.HasProcess)
            {
                _autoState = "No VRAM data, using fixed budget";
                return;
            }

            float total = _vram.TotalMb > 0 ? _vram.TotalMb : SystemInfo.graphicsMemorySize;
            float used = useSystem ? _vram.SystemUsedMb : _vram.ProcessUsedMb;
            float target = total - _autoHeadroomMB.Value;
            float room = target - used;

            float desiredMb = Texture.desiredTextureMemory / (1024f * 1024f);
            float nonStreamingMb = Texture.nonStreamingTextureMemory / (1024f * 1024f);
            float floor = Mathf.Max(_autoMinMB.Value, nonStreamingMb + 256f);
            float ceiling = Mathf.Max(floor, _autoMaxMB.Value);

            float next = _appliedBudget;
            if (room < -64f)
            {
                next -= Mathf.Min(-room, 256f);
                _autoState = "Lowering: VRAM over target by " + (-room).ToString("F0") + " MB";
            }
            else if (room > 256f && desiredMb > _appliedBudget - 64f)
            {
                // Only grow when textures actually want more than they have.
                next += Mathf.Min(room * 0.5f, 256f);
                _autoState = "Raising: " + room.ToString("F0") + " MB free and textures want more";
            }
            else
            {
                _autoState = "Holding: VRAM within target";
            }

            next = Mathf.Clamp(Mathf.Round(next / 32f) * 32f, floor, ceiling);
            if (Mathf.Abs(next - _appliedBudget) >= 32f)
            {
                _appliedBudget = next;
                ApplyMipSettings();
            }
        }

        #endregion

        #region Raid tracking

        private void ResolveGameTypes()
        {
            try
            {
                _gameWorldType = GameTypes.Find("EFT.GameWorld");
                Type closed = GameTypes.Singleton(_gameWorldType);
                if (closed == null) return;
                _singletonInstantiated = closed.GetProperty("Instantiated", BindingFlags.Static | BindingFlags.Public);
                _singletonInstance = closed.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public);
                _locationIdProp = _gameWorldType.GetProperty("LocationId", BindingFlags.Instance | BindingFlags.Public);
                _mainPlayerField = _gameWorldType.GetField("MainPlayer", BindingFlags.Instance | BindingFlags.Public);
            }
            catch (Exception ex)
            {
                Logger.LogWarning("[MipmapManager] Raid detection unavailable: " + ex.Message);
            }
        }

        private void TrackRaid()
        {
            if (_singletonInstantiated == null) return;

            object world = null;
            try
            {
                if ((bool)_singletonInstantiated.GetValue(null))
                    world = _singletonInstance.GetValue(null);
            }
            catch { world = null; }

            bool alive = world is UnityEngine.Object uo ? uo != null : world != null;

            if (alive)
            {
                string loc = null;
                try { loc = _locationIdProp?.GetValue(world) as string; } catch { }
                if (string.IsNullOrEmpty(loc) && world.GetType().Name.IndexOf("Hideout", StringComparison.OrdinalIgnoreCase) >= 0)
                    loc = "hideout";

                if (!_inRaid || (!string.IsNullOrEmpty(loc) && !string.Equals(loc, _currentMap, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!_inRaid) BeginRaid();
                    if (!string.IsNullOrEmpty(loc))
                    {
                        _currentMap = loc;
                        Logger.LogInfo("[MipmapManager] Entered " + MapName(loc) + ".");
                        OnBaseBudgetChanged();
                    }
                }

                // Count frames only once the player is actually spawned (not during loading).
                if (!_raidCounting)
                {
                    object player = null;
                    try { player = _mainPlayerField?.GetValue(world); } catch { }
                    if (player is UnityEngine.Object po ? po != null : player != null)
                    {
                        _raidCounting = true;
                        _frames.ResetRaid();
                    }
                }
            }
            else if (_inRaid)
            {
                EndRaid();
            }
        }

        private void BeginRaid()
        {
            _inRaid = true;
            _raidCounting = false;
            _currentMap = "";
            _raidPeakSystemVram = 0f;
            _raidPeakGameVram = 0f;
            _raidStutters = 0;
            _frames.ResetRaid();
        }

        private void EndRaid()
        {
            string map = _currentMap;
            bool counted = _raidCounting && _frames.RaidSeconds > 30;
            bool isHideout = string.Equals(map, "hideout", StringComparison.OrdinalIgnoreCase);

            _inRaid = false;
            _raidCounting = false;
            _currentMap = "";
            OnBaseBudgetChanged();
            _stutters.Flush();

            if (_raidSummary.Value && counted && !isHideout)
            {
                string text = BuildRaidSummary(map);
                Logger.LogInfo("[MipmapManager] " + text.Replace('\n', ' '));
                StartCoroutine(ShowSummaryWhenReady(text));
            }
        }

        private string BuildRaidSummary(string map)
        {
            TimeSpan t = TimeSpan.FromSeconds(_frames.RaidSeconds);
            float total = _vram.TotalMb > 0 ? _vram.TotalMb : SystemInfo.graphicsMemorySize;
            var sb = new StringBuilder(160);
            sb.Append("Raid summary: ").Append(MapName(map)).Append(", ")
              .Append((int)t.TotalMinutes).Append("m ").Append(t.Seconds).Append("s\n");
            sb.Append("Avg FPS ").Append(_frames.RaidAvgFps.ToString("F0"))
              .Append("  |  1% low ").Append(_frames.RaidOnePercentLowFps().ToString("F0")).Append('\n');
            sb.Append("Peak VRAM ").Append(Gb(_raidPeakSystemVram)).Append(" / ").Append(Gb(total)).Append(" GB")
              .Append("  |  Stutters ").Append(_raidStutters);
            return sb.ToString();
        }

        private IEnumerator ShowSummaryWhenReady(string text)
        {
            // Give the game time to load the post-raid screens, where notifications are visible.
            yield return new WaitForSecondsRealtime(6f);
            try
            {
                Type nm = GameTypes.Find("EFT.Communications.NotificationManager");
                Type durType = GameTypes.Find("EFT.Communications.ENotificationDurationType");
                Type iconType = GameTypes.Find("EFT.Communications.ENotificationIconType");
                MethodInfo show = nm?.GetMethod("DisplayMessageNotification", BindingFlags.Static | BindingFlags.Public);
                if (show == null || durType == null || iconType == null) yield break;

                object duration = Enum.Parse(durType, "Long");
                object icon = Enum.Parse(iconType, _overlayIcon.Value ?? "Default", true);
                show.Invoke(null, new object[] { text, duration, icon, null });
            }
            catch (Exception ex)
            {
                Logger.LogWarning("[MipmapManager] Could not show raid summary: " + ex.Message);
            }
        }

        private static string MapName(string id)
        {
            if (string.IsNullOrEmpty(id)) return "Unknown map";
            foreach (var m in Maps)
                if (string.Equals(m.Key, id, StringComparison.OrdinalIgnoreCase)) return m.Value;
            return id;
        }

        #endregion

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            ApplyMipSettings();
            StartCoroutine(ReapplyRoutine());
        }

        private IEnumerator ReapplyRoutine()
        {
            yield return new WaitForSecondsRealtime(2f);
            EnforceBudgetLock();
            yield return new WaitForSecondsRealtime(5f);
            EnforceBudgetLock();
        }

        private float _errorLogCooldown;
        private bool _styleIssueLogged;
        private int _overlayRebuilds;

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;

            // SettingChanged handlers start the animations and play the sounds.
            if (_compactHotkey.Value.IsDown())
            {
                if (!_showOverlay.Value) _showOverlay.Value = true;
                else _compactMode.Value = !_compactMode.Value;
            }
            else if (_toggleOverlayHotkey.Value.IsDown())
            {
                _showOverlay.Value = !_showOverlay.Value;
            }

            try
            {
                Tick(dt);
            }
            catch (Exception ex)
            {
                _errorLogCooldown -= dt;
                if (_errorLogCooldown <= 0f)
                {
                    _errorLogCooldown = 30f;
                    Logger.LogError("[MipmapManager] Update error: " + ex);
                }
            }
        }

        private void Tick(float dt)
        {

            if (dt > 0.0001f && dt < 1.0f)
            {
                _frames.Add(dt);
                if (_raidCounting)
                {
                    _frames.AddRaid(dt);
                    CheckStutter(dt);
                }
            }

            if (!_overlay.IsBuilt)
            {
                // Something removed the overlay's object (game or another mod). Rebuild it.
                _overlayRebuilds++;
                if (_overlayRebuilds <= 5)
                {
                    Logger.LogWarning("[MipmapManager] Overlay object was removed, rebuilding it (" + _overlayRebuilds + ").");
                    BuildOverlay();
                }
            }

            _overlay.Tick(dt);

            _sampleTimer += dt;
            if (_sampleTimer >= SampleInterval)
            {
                _sampleTimer = 0f;
                if (_frames.TakeWindow(out float wAvg, out float wWorst))
                    _graph.Push(wAvg, wWorst);
                if (_overlay.IsOnScreen && _overlay.IsStyled)
                    RefreshOverlay();
            }

            _slowTimer += dt;
            if (_slowTimer >= 1f)
            {
                _slowTimer = 0f;
                EnforceBudgetLock();
                TrackRaid();
                if (_raidCounting)
                {
                    if (_vram.SystemUsedMb > _raidPeakSystemVram) _raidPeakSystemVram = _vram.SystemUsedMb;
                    if (_vram.ProcessUsedMb > _raidPeakGameVram) _raidPeakGameVram = _vram.ProcessUsedMb;
                }
                if (_stutterLogger.Value && _stutters.Count > 0) _stutters.Flush();
            }

            _autoTimer += dt;
            if (_autoTimer >= 3f)
            {
                _autoTimer = 0f;
                AutoAdjustBudget();
            }

            // Slow starts can outlast the fallback timer, so keep looking for Tarkov's toast afterwards (never mid-raid).
            if (_overlay.IsBuilt && _overlay.IsFallback && !_inRaid)
            {
                _styleTimer += dt;
                if (_styleTimer >= 5f)
                {
                    _styleTimer = 0f;
                    _overlay.TryApplyGameStyle(_overlayIcon.Value, _logToastLayout.Value);
                }
            }
            else if (!_overlay.IsStyled && _overlay.IsBuilt)
            {
                _styleTimer += dt;
                _styleSearchElapsed += dt;
                if (_styleTimer >= 2f)
                {
                    _styleTimer = 0f;
                    if (_overlay.TryApplyGameStyle(_overlayIcon.Value, _logToastLayout.Value) ||
                        (_styleSearchElapsed > 15f && _overlay.ApplyFallbackStyle()))
                    {
                        _overlay.SetVisible(_showOverlay.Value, instant: false);
                    }
                    else if (_styleSearchElapsed > 15f && !_styleIssueLogged)
                    {
                        _styleIssueLogged = true;
                        Logger.LogWarning("[MipmapManager] Overlay still waiting for Tarkov's UI: " + _overlay.LastStyleIssue);
                    }
                }
            }
        }

        private void CheckStutter(float dt)
        {
            float ms = dt * 1000f;
            float avg = _frames.RollingAvgMs;
            if (ms >= 100f) _lastBigStutterTime = Time.unscaledTime;
            if (ms >= _stutterMinMs.Value && ms >= avg * _stutterMultiplier.Value)
            {
                _raidStutters++;
                if (_stutterLogger.Value)
                {
                    _stutters.Record(_currentMap, ms, avg, _vram.SystemUsedMb, _vram.ProcessUsedMb,
                        Texture.currentTextureMemory / (1024f * 1024f), _appliedBudget,
                        (int)Texture.streamingTexturePendingLoadCount);
                }
            }
            else if (_stutterLogger.Value)
            {
                _stutters.TrackGc();
            }
        }

        private void RefreshOverlay()
        {
            _frames.ComputeRecent(out float fps, out float ms, out float low);

            float total = _vram.TotalMb > 0 ? _vram.TotalMb : SystemInfo.graphicsMemorySize;
            float sys = _vram.HasSystem ? _vram.SystemUsedMb : _vram.ProcessUsedMb;
            float texMb = Texture.currentTextureMemory / (1024f * 1024f);
            float budget = QualitySettings.streamingMipmapsMemoryBudget;

            _top.Length = 0;
            _top.Append("FPS ").Append(Mathf.RoundToInt(fps))
                .Append("    1% LOW ").Append(Mathf.RoundToInt(low))
                .Append("    ").Append(ms.ToString("F1")).Append(" ms");

            _bottom.Length = 0;
            _bottom.Append("VRAM ").Append(Gb(sys)).Append(" / ").Append(Gb(total)).Append(" GB");
            if (_vram.HasProcess && _vram.HasSystem)
                _bottom.Append("  (Tarkov ").Append(Gb(_vram.ProcessUsedMb)).Append(')');
            _bottom.Append('\n');
            _bottom.Append("Mip budget ").Append(texMb.ToString("F0")).Append(" / ").Append(budget.ToString("F0")).Append(" MB");
            if (_autoBudget.Value) _bottom.Append("  (auto)");

            if (_overlayStreamingLines.Value)
            {
                float desired = Texture.desiredTextureMemory / (1024f * 1024f);
                _bottom.Append('\n').Append("Textures wanted ").Append(desired.ToString("F0")).Append(" MB");
                _bottom.Append('\n').Append("Pending loads ").Append(Texture.streamingTexturePendingLoadCount);
            }

            _overlay.SetText(_top, _bottom);
            UpdateAlert(sys, total);
            if (!_overlay.IsCompact) _graph.Redraw(); // the strip hides the graph, so skip drawing it
        }

        private float _lastBigStutterTime = -100f;
        private float _alertUntil;

        /// <summary>Red icon while VRAM is nearly full, textures are being cut hard, or right after a big stutter.
        /// Stays red for at least 3 seconds so it doesn't flicker.</summary>
        private void UpdateAlert(float usedMb, float totalMb)
        {
            if (!_alertIcon.Value)
            {
                _overlay.SetAlert(false);
                return;
            }

            float now = Time.unscaledTime;
            float droppedMb = (Texture.desiredTextureMemory / (1024f * 1024f)) - QualitySettings.streamingMipmapsMemoryBudget;
            bool vramFull = totalMb > 0f && usedMb > 0f && totalMb - usedMb < _alertFreeMB.Value;
            bool texturesCut = droppedMb > 512f;
            bool stutter = now - _lastBigStutterTime < 3f;

            if (vramFull || texturesCut || stutter) _alertUntil = now + 3f;
            _overlay.SetAlert(now < _alertUntil);
        }

        private static string Gb(float mb) => (mb / 1024f).ToString("F1");

        private void BuildOverlay()
        {
            _overlay.Build(_graph.Texture, transform);
            ApplyOverlayPlacement();
            _overlay.SetVisible(_showOverlay.Value, instant: true);
            _overlay.SetCompact(_compactMode.Value, instant: true);
            _styleTimer = 0f;
            _styleSearchElapsed = 0f;
            _styleIssueLogged = false;
        }

        private void ApplyOverlayPlacement()
        {
            _overlay?.SetPlacement(_overlayX.Value, _overlayY.Value, _overlayScale.Value);
        }

        /// <summary>Custom drawer for the F12 menu: a live, read-only streaming health readout.</summary>
        private void DrawHealth(ConfigEntryBase entry)
        {
            if (Time.unscaledTime - _healthTextTime > 0.5f)
            {
                _healthTextTime = Time.unscaledTime;
                _healthText = BuildHealthText();
            }
            GUILayout.Label(_healthText, GUILayout.ExpandWidth(true));
        }

        private string BuildHealthText()
        {
            const float mbDiv = 1024f * 1024f;
            float desired = Texture.desiredTextureMemory / mbDiv;
            float target = Texture.targetTextureMemory / mbDiv;
            float current = Texture.currentTextureMemory / mbDiv;
            float nonStreaming = Texture.nonStreamingTextureMemory / mbDiv;
            float budget = QualitySettings.streamingMipmapsMemoryBudget;
            float total = _vram.TotalMb > 0 ? _vram.TotalMb : SystemInfo.graphicsMemorySize;

            string status = desired <= budget
                ? "Healthy: every texture fits at full detail"
                : "Budget too low: about " + (desired - budget).ToString("F0") + " MB of texture detail is being dropped";

            var sb = new StringBuilder(600);
            sb.Append("Status: ").Append(status).Append('\n');
            sb.Append("Budget: ").Append(budget.ToString("F0")).Append(" MB from ").Append(_budgetSource)
              .Append(_autoBudget.Value ? ", auto on" : ", auto off").Append('\n');
            sb.Append("Auto budget: ").Append(_autoState).Append('\n');
            sb.Append("Textures loaded: ").Append(current.ToString("F0")).Append(" MB\n");
            sb.Append("Textures wanted: ").Append(desired.ToString("F0")).Append(" MB (Unity target ").Append(target.ToString("F0")).Append(" MB)\n");
            sb.Append("Non-streamed textures: ").Append(nonStreaming.ToString("F0")).Append(" MB\n");
            sb.Append("Streaming textures: ").Append(Texture.streamingTextureCount)
              .Append(", pending ").Append(Texture.streamingTexturePendingLoadCount)
              .Append(", loading ").Append(Texture.streamingTextureLoadingCount).Append('\n');
            sb.Append("GPU: ").Append(_vram.AdapterName).Append('\n');
            sb.Append("VRAM all apps: ").Append(_vram.HasSystem ? _vram.SystemUsedMb.ToString("F0") + " MB" : "unavailable")
              .Append(" of ").Append(total.ToString("F0")).Append(" MB\n");
            sb.Append("VRAM Tarkov: ").Append(_vram.HasProcess ? _vram.ProcessUsedMb.ToString("F0") + " MB" : "unavailable")
              .Append(", Windows budget for Tarkov ").Append(_vram.HasProcess ? _vram.ProcessBudgetMb.ToString("F0") + " MB" : "unavailable").Append('\n');
            sb.Append("Budget resets caught: ").Append(_resetCount).Append(" (last: ").Append(_lastReset).Append(')');
            if (_stutterLogger.Value) sb.Append('\n').Append("Stutters logged: ").Append(_stutters.Count);
            return sb.ToString();
        }
    }
}
