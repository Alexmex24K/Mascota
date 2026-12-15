using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using DesktopPet.Core.Assistant;
using DesktopPet.Core.Configuration;
using DesktopPet.Core.Input;
using DesktopPet.Core.Rendering;
using DesktopPet.Core.Voice;
using DesktopPet.Services;
using DesktopPet.Services.Voice;
using Microsoft.Extensions.Logging;

namespace DesktopPet.UI;

/// <summary>
/// 3-tab pixel-art configuration window:
/// - Tab 1 (IA y Velocidad): Gemini / OpenRouter token, live model list, thinking effort & fast mode.
/// - Tab 2 (Pulpo y Skins): Monitor assignment, live 4-palette skin switcher, and MusicVibe toggle.
/// - Tab 3 (Atajos y Sistema): Interactive global hotkey recorder, Pomodoro presets, and Windows startup.
/// </summary>
public partial class AssistantSetupWindow : Window
{
    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x8F, 0xB1));
    private static readonly IBrush WorkingBrush = PixelArtFrame.IceBlueBrush;
    private static readonly IBrush OkBrush = PixelArtFrame.IceBlueBrush;
    private static readonly IBrush QuietBrush = PixelArtFrame.PurpleBrush;

    private static readonly (string Label, string Value)[] EffortOptions =
    {
        ("Predeterminado (del modelo)", ""),
        ("Minimo (minimal — mas rapido)", "minimal"),
        ("Bajo (low — ligero)", "low"),
        ("Medio (medium — equilibrado)", "medium"),
        ("Alto (high — razonamiento profundo)", "high"),
    };

    private static readonly VoiceEngineMode[] VoiceEngineOptions =
    {
        VoiceEngineMode.Auto,
        VoiceEngineMode.GeminiAudio,
        VoiceEngineMode.GroqWhisper,
        VoiceEngineMode.WindowsOffline,
    };

    private readonly AssistantService _assistant;
    private readonly ApiKeyStore _keys;
    private readonly AssistantPrefsStore _prefs;
    private readonly DisplayPrefsStore _displayPrefs;
    private readonly AppPrefsStore _appPrefs;
    private readonly Win32GlobalHotkeyService _hotkeys;
    private readonly VoiceOrchestratorService _voice;
    private readonly IWindowsStartupService _startup;
    private readonly AvaloniaScreenBoundsProvider _boundsProvider;
    private readonly PetEngineService _engine;
    private readonly IReadOnlyList<AssistantProviderSettings> _providers;
    private readonly ILogger<AssistantSetupWindow> _logger;

    private Button _tabAiButton = null!;
    private Button _tabPetButton = null!;
    private Button _tabSystemButton = null!;
    private StackPanel _tabAiPanel = null!;
    private StackPanel _tabPetPanel = null!;
    private ScrollViewer _tabSystemScroll = null!;

    private ComboBox _providerPicker = null!;
    private TextBlock _providerNote = null!;
    private TextBlock _providerBadge = null!;
    private TextBox _keyBox = null!;
    private ComboBox _modelPicker = null!;
    private Button _loadModelsButton = null!;
    private TextBlock _modelsHint = null!;
    private ComboBox _effortPicker = null!;
    private CheckBox _fastDefaultCheck = null!;

    private ComboBox _screenPicker = null!;
    private CheckBox _musicVibeCheck = null!;
    private Dictionary<string, Button> _skinButtons = new(StringComparer.OrdinalIgnoreCase);

    private TextBlock _hotkeyDisplayText = null!;
    private TextBlock _hotkeyHint = null!;
    private Button _recordHotkeyButton = null!;
    private TextBlock _pttDisplayText = null!;
    private TextBlock _pttHint = null!;
    private Button _recordPttButton = null!;
    private ComboBox _voiceEnginePicker = null!;
    private StackPanel _groqKeyPanel = null!;
    private TextBox _groqKeyBox = null!;
    private TextBlock _groqKeyStatus = null!;
    private ComboBox _voiceMicPicker = null!;
    private CheckBox _voiceAutoSendCheck = null!;
    private CheckBox _voiceToggleModeCheck = null!;
    private CheckBox _voicePauseMusicCheck = null!;
    private NumericUpDown _pomoWorkInput = null!;
    private NumericUpDown _pomoBreakInput = null!;
    private CheckBox _startupCheck = null!;
    private CheckBox _desktopCommandsCheck = null!;
    private CheckBox _fileCloudCommandsCheck = null!;
    private CheckBox _cliCommandsCheck = null!;

    private TextBlock _status = null!;
    private Button _connectButton = null!;
    private Button _clearKeyButton = null!;
    private Button _signupButton = null!;
    private Button _revealButton = null!;
    private TextBlock _lengthHint = null!;

    private CancellationTokenSource? _checking;
    private CancellationTokenSource? _loadingModels;

    private AssistantProviderSettings _selectedProvider;
    private IReadOnlyList<string> _loadedModels = Array.Empty<string>();
    private IReadOnlyList<DisplayScreenInfo> _availableScreens = Array.Empty<DisplayScreenInfo>();
    private IReadOnlyList<string> _availableMics = Array.Empty<string>();
    private bool _populatingUi;
    private bool _recordingHotkey;
    private bool _recordingPtt;

    /// <summary>Raised once a key/model configuration has been proven and stored.</summary>
    public event Action? Configured;

    /// <summary>Raised when the user switches the pixel-art palette skin.</summary>
    public event Action<PetThemePalette>? PaletteSelected;

    /// <summary>Raised when MusicVibe toggle changes.</summary>
    public event Action<bool>? MusicVibeToggled;

    /// <summary>Raised when the global hotkey changes so hint badges can refresh.</summary>
    public event Action? HotkeyChanged;

    public AssistantSetupWindow(
        AssistantService assistant,
        ApiKeyStore keys,
        AssistantPrefsStore prefs,
        DisplayPrefsStore displayPrefs,
        AppPrefsStore appPrefs,
        Win32GlobalHotkeyService hotkeys,
        VoiceOrchestratorService voice,
        IWindowsStartupService startup,
        AvaloniaScreenBoundsProvider boundsProvider,
        PetEngineService engine,
        IConfigurationService config,
        ILogger<AssistantSetupWindow> logger)
    {
        _assistant = assistant;
        _keys = keys;
        _prefs = prefs;
        _displayPrefs = displayPrefs;
        _appPrefs = appPrefs;
        _hotkeys = hotkeys;
        _voice = voice;
        _startup = startup;
        _boundsProvider = boundsProvider;
        _engine = engine;
        _logger = logger;
        _providers = config.Settings.Assistant.Providers.Length > 0
            ? config.Settings.Assistant.Providers
            : new[] { new AssistantProviderSettings { Name = "gemini", SignupUrl = "https://aistudio.google.com/apikey" } };
        _selectedProvider = _providers[0];

        InitializeComponent();

        _tabAiButton = this.FindControl<Button>("TabAiButton")!;
        _tabPetButton = this.FindControl<Button>("TabPetButton")!;
        _tabSystemButton = this.FindControl<Button>("TabSystemButton")!;
        _tabAiPanel = this.FindControl<StackPanel>("TabAiPanel")!;
        _tabPetPanel = this.FindControl<StackPanel>("TabPetPanel")!;
        _tabSystemScroll = this.FindControl<ScrollViewer>("TabSystemScroll")!;

        _providerPicker = this.FindControl<ComboBox>("ProviderPicker")!;
        _providerNote = this.FindControl<TextBlock>("ProviderNote")!;
        _providerBadge = this.FindControl<TextBlock>("ProviderBadge")!;
        _keyBox = this.FindControl<TextBox>("KeyBox")!;
        _modelPicker = this.FindControl<ComboBox>("ModelPicker")!;
        _loadModelsButton = this.FindControl<Button>("LoadModelsButton")!;
        _modelsHint = this.FindControl<TextBlock>("ModelsHint")!;
        _effortPicker = this.FindControl<ComboBox>("EffortPicker")!;
        _fastDefaultCheck = this.FindControl<CheckBox>("FastDefaultCheck")!;

        _screenPicker = this.FindControl<ComboBox>("ScreenPicker")!;
        _musicVibeCheck = this.FindControl<CheckBox>("MusicVibeCheck")!;
        _skinButtons = new Dictionary<string, Button>(StringComparer.OrdinalIgnoreCase)
        {
            [PetThemePalette.Classic.Id] = this.FindControl<Button>("SkinClassicButton")!,
            [PetThemePalette.Coral.Id] = this.FindControl<Button>("SkinCoralButton")!,
            [PetThemePalette.Cyan.Id] = this.FindControl<Button>("SkinCyanButton")!,
            [PetThemePalette.Emerald.Id] = this.FindControl<Button>("SkinEmeraldButton")!,
        };

        _hotkeyDisplayText = this.FindControl<TextBlock>("HotkeyDisplayText")!;
        _hotkeyHint = this.FindControl<TextBlock>("HotkeyHint")!;
        _recordHotkeyButton = this.FindControl<Button>("RecordHotkeyButton")!;
        _pttDisplayText = this.FindControl<TextBlock>("PttDisplayText")!;
        _pttHint = this.FindControl<TextBlock>("PttHint")!;
        _recordPttButton = this.FindControl<Button>("RecordPttButton")!;
        _voiceEnginePicker = this.FindControl<ComboBox>("VoiceEnginePicker")!;
        _groqKeyPanel = this.FindControl<StackPanel>("GroqKeyPanel")!;
        _groqKeyBox = this.FindControl<TextBox>("GroqKeyBox")!;
        _groqKeyStatus = this.FindControl<TextBlock>("GroqKeyStatus")!;
        _voiceMicPicker = this.FindControl<ComboBox>("VoiceMicPicker")!;
        _voiceAutoSendCheck = this.FindControl<CheckBox>("VoiceAutoSendCheck")!;
        _voiceToggleModeCheck = this.FindControl<CheckBox>("VoiceToggleModeCheck")!;
        _voicePauseMusicCheck = this.FindControl<CheckBox>("VoicePauseMusicCheck")!;
        _pomoWorkInput = this.FindControl<NumericUpDown>("PomoWorkInput")!;
        _pomoBreakInput = this.FindControl<NumericUpDown>("PomoBreakInput")!;
        _startupCheck = this.FindControl<CheckBox>("StartupCheck")!;
        _desktopCommandsCheck = this.FindControl<CheckBox>("DesktopCommandsCheck")!;
        _fileCloudCommandsCheck = this.FindControl<CheckBox>("FileCloudCommandsCheck")!;
        _cliCommandsCheck = this.FindControl<CheckBox>("CliCommandsCheck")!;

        _status = this.FindControl<TextBlock>("StatusText")!;
        _connectButton = this.FindControl<Button>("ConnectButton")!;
        _clearKeyButton = this.FindControl<Button>("ClearKeyButton")!;
        _signupButton = this.FindControl<Button>("SignupButton")!;
        _revealButton = this.FindControl<Button>("RevealButton")!;
        _lengthHint = this.FindControl<TextBlock>("LengthHint")!;

        WireTabs();
        WireAiControls();
        WirePetControls();
        WireSystemControls();

        KeyDown += OnWindowKeyDown;
        this.FindControl<Button>("LaterButton")!.Click += (_, _) => Hide();
        this.FindControl<Border>("DragHandle")!.PointerPressed += (_, e) => BeginMoveDrag(e);
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private void WireTabs()
    {
        _tabAiButton.Click += (_, _) => SelectTab(0);
        _tabPetButton.Click += (_, _) => SelectTab(1);
        _tabSystemButton.Click += (_, _) => SelectTab(2);
    }

    private void SelectTab(int index)
    {
        StopRecordingHotkey();
        StopRecordingPtt();
        _tabAiPanel.IsVisible = index == 0;
        _tabPetPanel.IsVisible = index == 1;
        _tabSystemScroll.IsVisible = index == 2;

        SetTabStyle(_tabAiButton, index == 0);
        SetTabStyle(_tabPetButton, index == 1);
        SetTabStyle(_tabSystemButton, index == 2);

        _connectButton.IsVisible = index == 0;
        _clearKeyButton.IsVisible = index == 0 && _keys.Has(_selectedProvider.Name);
    }

    private static void SetTabStyle(Button btn, bool active)
    {
        btn.Classes.Set("tabActive", active);
        btn.Classes.Set("tabBtn", !active);
    }

    private void WireAiControls()
    {
        _effortPicker.ItemsSource = EffortOptions.Select(o => o.Label).ToArray();
        PopulateProviders();
        _providerPicker.SelectionChanged += (_, _) => OnProviderSelected();
        _connectButton.Click += (_, _) => _ = SaveOrConnectAsync();
        _clearKeyButton.Click += (_, _) => ClearCurrentKey();
        _loadModelsButton.Click += (_, _) => _ = LoadModelsAsync();
        this.FindControl<Button>("PasteButton")!.Click += (_, _) => _ = PasteAsync();
        _revealButton.Click += (_, _) => ToggleReveal();
        _keyBox.TextChanged += (_, _) => UpdateLengthHint();
        _signupButton.Click += (_, _) => OpenSignup();
        _keyBox.KeyDown += OnKeyBoxKeyDown;
        _fastDefaultCheck.IsCheckedChanged += (_, _) =>
        {
            if (_populatingUi) return;
            _appPrefs.Current.FastModeDefault = _fastDefaultCheck.IsChecked == true;
            _appPrefs.Save();
            SetStatus(_appPrefs.Current.FastModeDefault ? "Modo Rapido activado por defecto." : "Modo estandar activado por defecto.", OkBrush);
        };
    }

    private void WirePetControls()
    {
        _screenPicker.SelectionChanged += (_, _) => OnScreenSelected();

        foreach (var palette in PetThemePalette.All)
        {
            var p = palette;
            if (_skinButtons.TryGetValue(p.Id, out var btn))
            {
                btn.Click += (_, _) => SelectPalette(p);
            }
        }

        _musicVibeCheck.IsCheckedChanged += (_, _) =>
        {
            if (_populatingUi) return;
            var enabled = _musicVibeCheck.IsChecked == true;
            _appPrefs.Current.MusicVibeEnabled = enabled;
            _appPrefs.Save();
            MusicVibeToggled?.Invoke(enabled);
            SetStatus(enabled ? "Reaccion musical activada." : "Reaccion musical desactivada.", OkBrush);
        };
    }

    private void WireSystemControls()
    {
        _recordHotkeyButton.Click += (_, _) => ToggleHotkeyRecording();
        this.FindControl<Button>("ClearHotkeyButton")!.Click += (_, _) => ApplyHotkey(string.Empty);
        this.FindControl<Button>("ResetHotkeyButton")!.Click += (_, _) => ApplyHotkey(HotkeySpec.Default.Format());

        _recordPttButton.Click += (_, _) => TogglePttRecording();
        this.FindControl<Button>("ClearPttButton")!.Click += (_, _) => ApplyPttHotkey(string.Empty);
        this.FindControl<Button>("ResetPttButton")!.Click += (_, _) => ApplyPttHotkey(PushToTalkKeySpec.Default.Format());

        _voiceEnginePicker.ItemsSource = VoiceEngineOptions.Select(VoiceEngineModeHelper.DisplayLabel).ToArray();
        _voiceEnginePicker.SelectionChanged += (_, _) =>
        {
            if (_populatingUi) return;
            var idx = Math.Clamp(_voiceEnginePicker.SelectedIndex, 0, VoiceEngineOptions.Length - 1);
            var mode = VoiceEngineOptions[idx];
            _appPrefs.Current.VoiceEngine = VoiceEngineModeHelper.ToConfigId(mode);
            _appPrefs.Save();
            UpdateGroqPanelVisibility();
            SetStatus($"Interprete de voz: {VoiceEngineModeHelper.DisplayLabel(mode)}.", OkBrush);
        };

        this.FindControl<Button>("SaveGroqKeyButton")!.Click += (_, _) =>
        {
            var key = (_groqKeyBox.Text ?? string.Empty).Trim();
            _keys.Save("groq", key);
            _groqKeyBox.Text = string.Empty;
            UpdateGroqPanelVisibility();
            SetStatus(key.Length > 0 ? "Clave Groq guardada para Whisper v3 Turbo." : "Clave Groq borrada.", OkBrush);
        };

        this.FindControl<Button>("RefreshMicButton")!.Click += (_, _) =>
        {
            _populatingUi = true;
            RefreshMicPicker();
            _populatingUi = false;
            SetStatus(
                _availableMics.Count == 0
                    ? "No se detectaron microfonos conectados en Windows."
                    : $"{_availableMics.Count} microfono(s) detectado(s).",
                _availableMics.Count == 0 ? ErrorBrush : OkBrush);
        };

        _voiceMicPicker.SelectionChanged += (_, _) =>
        {
            if (_populatingUi) return;
            var idx = _voiceMicPicker.SelectedIndex;
            _appPrefs.Current.VoiceMicrophoneName = idx > 0 && idx <= _availableMics.Count
                ? _availableMics[idx - 1]
                : string.Empty;
            _appPrefs.Save();
            SetStatus(
                string.IsNullOrEmpty(_appPrefs.Current.VoiceMicrophoneName)
                    ? "Microfono: predeterminado de Windows."
                    : $"Microfono seleccionado: {_appPrefs.Current.VoiceMicrophoneName}.",
                OkBrush);
        };

        _voiceAutoSendCheck.IsCheckedChanged += (_, _) =>
        {
            if (_populatingUi) return;
            _appPrefs.Current.VoiceAutoSend = _voiceAutoSendCheck.IsChecked == true;
            _appPrefs.Save();
            SetStatus(_appPrefs.Current.VoiceAutoSend ? "Voz: envio automatico al soltar activado." : "Voz: dictara en la caja para revisar antes de enviar.", OkBrush);
        };

        _voiceToggleModeCheck.IsCheckedChanged += (_, _) =>
        {
            if (_populatingUi) return;
            _appPrefs.Current.PushToTalkToggleMode = _voiceToggleModeCheck.IsChecked == true;
            _appPrefs.Save();
            _voice.UpdateHotkey(_appPrefs.Current.PushToTalkHotkey, _appPrefs.Current.PushToTalkToggleMode);
            SetStatus(_appPrefs.Current.PushToTalkToggleMode ? "Voz en modo toque (1 toque empieza, 1 toque envia)." : "Voz en modo mantener pulsado (Push-to-Talk).", OkBrush);
        };

        _voicePauseMusicCheck.IsCheckedChanged += (_, _) =>
        {
            if (_populatingUi) return;
            _appPrefs.Current.VoicePauseMusicWhileTalking = _voicePauseMusicCheck.IsChecked == true;
            _appPrefs.Save();
            SetStatus(_appPrefs.Current.VoicePauseMusicWhileTalking ? "La musica se pausara mientras hablas." : "La musica seguira sonando mientras hablas.", OkBrush);
        };

        _pomoWorkInput.ValueChanged += (_, _) =>
        {
            if (_populatingUi) return;
            _appPrefs.Current.PomodoroWorkMinutes = Math.Clamp((int)(_pomoWorkInput.Value ?? 25), 1, 180);
            _appPrefs.Save();
            SetStatus($"Pomodoro enfoque guardado: {_appPrefs.Current.PomodoroWorkMinutes} min.", OkBrush);
        };

        _pomoBreakInput.ValueChanged += (_, _) =>
        {
            if (_populatingUi) return;
            _appPrefs.Current.PomodoroBreakMinutes = Math.Clamp((int)(_pomoBreakInput.Value ?? 5), 1, 60);
            _appPrefs.Save();
            SetStatus($"Pomodoro descanso guardado: {_appPrefs.Current.PomodoroBreakMinutes} min.", OkBrush);
        };

        _startupCheck.IsCheckedChanged += (_, _) =>
        {
            if (_populatingUi) return;
            var want = _startupCheck.IsChecked == true;
            if (_startup.TrySetEnabled(want, out var err))
            {
                SetStatus(want ? "DesktopPet iniciara con Windows." : "Inicio automatico con Windows desactivado.", OkBrush);
            }
            else
            {
                _populatingUi = true;
                _startupCheck.IsChecked = !want;
                _populatingUi = false;
                SetStatus(err ?? "No se pudo cambiar el inicio con Windows.", ErrorBrush);
            }
        };

        _desktopCommandsCheck.IsCheckedChanged += (_, _) =>
        {
            if (_populatingUi) return;
            _appPrefs.Current.DesktopCommandsEnabled = _desktopCommandsCheck.IsChecked == true;
            _appPrefs.Save();
            SetStatus(_appPrefs.Current.DesktopCommandsEnabled ? "Comandos del pulpo activados." : "Comandos del pulpo desactivados.", OkBrush);
        };

        _fileCloudCommandsCheck.IsCheckedChanged += (_, _) =>
        {
            if (_populatingUi) return;
            _appPrefs.Current.FileAndCloudCommandsEnabled = _fileCloudCommandsCheck.IsChecked == true;
            _appPrefs.Save();
            SetStatus(_appPrefs.Current.FileAndCloudCommandsEnabled ? "Gestion de archivos y nube activada (con confirmacion)." : "Gestion de archivos y nube desactivada.", OkBrush);
        };

        _cliCommandsCheck.IsCheckedChanged += (_, _) =>
        {
            if (_populatingUi) return;
            _appPrefs.Current.CliCommandsEnabled = _cliCommandsCheck.IsChecked == true;
            _appPrefs.Save();
            SetStatus(_appPrefs.Current.CliCommandsEnabled ? "Comandos de terminal CLI activados (siempre con confirmacion)." : "Comandos de terminal CLI desactivados.", OkBrush);
        };
    }

    public void ShowSetup()
    {
        StopRecordingHotkey();
        StopRecordingPtt();
        _populatingUi = true;
        try
        {
            RefreshProviderListLabels();
            RefreshScreenPicker();
            RefreshMicPicker();
            _keyBox.Text = string.Empty;
            _groqKeyBox.Text = string.Empty;
            _lengthHint.Text = string.Empty;
            _fastDefaultCheck.IsChecked = _appPrefs.Current.FastModeDefault;
            _musicVibeCheck.IsChecked = _appPrefs.Current.MusicVibeEnabled;
            _pomoWorkInput.Value = _appPrefs.Current.PomodoroWorkMinutes;
            _pomoBreakInput.Value = _appPrefs.Current.PomodoroBreakMinutes;
            _startupCheck.IsChecked = _startup.IsEnabled();
            _desktopCommandsCheck.IsChecked = _appPrefs.Current.DesktopCommandsEnabled;
            _fileCloudCommandsCheck.IsChecked = _appPrefs.Current.FileAndCloudCommandsEnabled;
            _cliCommandsCheck.IsChecked = _appPrefs.Current.CliCommandsEnabled;
            _voiceAutoSendCheck.IsChecked = _appPrefs.Current.VoiceAutoSend;
            _voiceToggleModeCheck.IsChecked = _appPrefs.Current.PushToTalkToggleMode;
            _voicePauseMusicCheck.IsChecked = _appPrefs.Current.VoicePauseMusicWhileTalking;
            var activeMode = VoiceEngineModeHelper.Parse(_appPrefs.Current.VoiceEngine);
            var modeIdx = Array.IndexOf(VoiceEngineOptions, activeMode);
            _voiceEnginePicker.SelectedIndex = modeIdx >= 0 ? modeIdx : 0;
            UpdateGroqPanelVisibility();
            RefreshHotkeyDisplay();
            RefreshPttDisplay();
            HighlightActiveSkin(_appPrefs.Current.PaletteId);
            UpdateSelectedProviderUi();
        }
        finally
        {
            _populatingUi = false;
        }

        SelectTab(0);
        SetStatus(string.Empty, QuietBrush);
        Show();
        Activate();
        _keyBox.Focus();

        if (_keys.Has(_selectedProvider.Name))
        {
            _ = LoadModelsAsync();
        }
    }

    private void SelectPalette(PetThemePalette palette)
    {
        _appPrefs.Current.PaletteId = palette.Id;
        _appPrefs.Save();
        HighlightActiveSkin(palette.Id);
        PaletteSelected?.Invoke(palette);
        SetStatus($"Paleta aplicada: {palette.DisplayName}.", OkBrush);
    }

    private void HighlightActiveSkin(string paletteId)
    {
        foreach (var (id, btn) in _skinButtons)
        {
            var isCurrent = string.Equals(id, paletteId, StringComparison.OrdinalIgnoreCase);
            btn.BorderBrush = isCurrent ? PixelArtFrame.IceBlueBrush : PixelArtFrame.ElevatedBrush;
        }
    }

    private void ToggleHotkeyRecording()
    {
        if (_recordingHotkey)
        {
            StopRecordingHotkey();
            return;
        }

        _recordingHotkey = true;
        _recordHotkeyButton.Content = "Cancelar";
        _hotkeyDisplayText.Text = "Presiona una combinacion...";
        _hotkeyHint.Text = "Usa Ctrl, Alt o Shift + una tecla (Esc para cancelar).";
    }

    private void StopRecordingHotkey()
    {
        if (!_recordingHotkey)
        {
            return;
        }

        _recordingHotkey = false;
        _recordHotkeyButton.Content = "Grabar...";
        RefreshHotkeyDisplay();
        _hotkeyHint.Text = "Pulsa 'Grabar...' y presiona Ctrl/Alt/Shift + una tecla (ej. Alt+Space o Ctrl+Shift+P).";
    }

    private void RefreshHotkeyDisplay()
    {
        var label = _appPrefs.Current.GlobalHotkey;
        _hotkeyDisplayText.Text = string.IsNullOrWhiteSpace(label) ? "(Desactivado)" : label;
    }

    private void ApplyHotkey(string hotkeyText)
    {
        StopRecordingHotkey();
        if (_hotkeys.TryRegister(hotkeyText, out var error))
        {
            _appPrefs.Current.GlobalHotkey = _hotkeys.ActiveHotkeyLabel;
            _appPrefs.Save();
            RefreshHotkeyDisplay();
            HotkeyChanged?.Invoke();
            SetStatus(
                string.IsNullOrWhiteSpace(_hotkeys.ActiveHotkeyLabel)
                    ? "Atajo global desactivado."
                    : $"Atajo global activo: {_hotkeys.ActiveHotkeyLabel}.",
                OkBrush);
        }
        else
        {
            SetStatus(error ?? "No se pudo registrar el atajo.", ErrorBrush);
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (_recordingPtt)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                StopRecordingPtt();
                return;
            }

            if (PushToTalkKeySpec.TryFromAvaloniaKey(e.KeyModifiers, e.Key, out var pttSpec))
            {
                e.Handled = true;
                ApplyPttHotkey(pttSpec.Format());
            }

            return;
        }

        if (_recordingHotkey)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                StopRecordingHotkey();
                return;
            }

            if (HotkeySpec.TryFromAvaloniaKey(e.KeyModifiers, e.Key, out var spec))
            {
                e.Handled = true;
                ApplyHotkey(spec.Format());
            }

            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Hide();
        }
    }

    private void TogglePttRecording()
    {
        if (_recordingPtt)
        {
            StopRecordingPtt();
            return;
        }

        StopRecordingHotkey();
        _recordingPtt = true;
        _voice.SetRebindPaused(true);
        _recordPttButton.Content = "Cancelar";
        _pttDisplayText.Text = "Presiona una tecla (ej. F8)...";
        _pttHint.Text = "Pulsa F1-F12, RightCtrl, Pause o combinacion (Esc para cancelar).";
    }

    private void StopRecordingPtt()
    {
        if (!_recordingPtt)
        {
            return;
        }

        _recordingPtt = false;
        _voice.SetRebindPaused(false);
        _recordPttButton.Content = "Grabar...";
        RefreshPttDisplay();
        _pttHint.Text = "Manten pulsada la tecla para hablar y sueltala para ejecutar (ej. F8, F9, RightCtrl o Ctrl+Alt+V).";
    }

    private void RefreshPttDisplay()
    {
        var label = _appPrefs.Current.PushToTalkHotkey;
        _pttDisplayText.Text = string.IsNullOrWhiteSpace(label) ? "(Desactivado)" : label;
    }

    private void ApplyPttHotkey(string keyText)
    {
        StopRecordingPtt();
        if (string.IsNullOrWhiteSpace(keyText))
        {
            _voice.UpdateHotkey(string.Empty, _appPrefs.Current.PushToTalkToggleMode);
            _appPrefs.Current.PushToTalkHotkey = string.Empty;
            _appPrefs.Save();
            RefreshPttDisplay();
            HotkeyChanged?.Invoke();
            SetStatus("Tecla Push-to-Talk desactivada.", OkBrush);
            return;
        }

        if (_voice.UpdateHotkey(keyText, _appPrefs.Current.PushToTalkToggleMode))
        {
            _appPrefs.Current.PushToTalkHotkey = keyText;
            _appPrefs.Save();
            RefreshPttDisplay();
            HotkeyChanged?.Invoke();
            SetStatus($"Tecla Pulsar para hablar activa: {keyText}.", OkBrush);
        }
        else
        {
            SetStatus("Tecla invalida para Pulsar para hablar. Usa F1-F12, RightCtrl o Ctrl/Alt+tecla.", ErrorBrush);
        }
    }

    private void UpdateGroqPanelVisibility()
    {
        var mode = VoiceEngineModeHelper.Parse(_appPrefs.Current.VoiceEngine);
        _groqKeyPanel.IsVisible = mode == VoiceEngineMode.GroqWhisper;
        _groqKeyStatus.Text = _keys.Has("groq")
            ? "Clave Groq guardada y lista (whisper-large-v3-turbo)."
            : "Sin clave Groq guardada. Dejala vacia para borrarla o pega tu clave gratuita.";
    }

    private void RefreshMicPicker()
    {
        _availableMics = _voice.ListMicrophones();
        var items = new List<string>(_availableMics.Count + 1)
        {
            _availableMics.Count == 0
                ? "Predeterminado de Windows (ningun microfono conectado)"
                : "Predeterminado de Windows",
        };
        items.AddRange(_availableMics);
        _voiceMicPicker.ItemsSource = items;

        var saved = _appPrefs.Current.VoiceMicrophoneName;
        var foundIdx = -1;
        if (!string.IsNullOrWhiteSpace(saved))
        {
            for (var i = 0; i < _availableMics.Count; i++)
            {
                if (string.Equals(_availableMics[i], saved, StringComparison.OrdinalIgnoreCase))
                {
                    foundIdx = i + 1;
                    break;
                }
            }
        }

        _voiceMicPicker.SelectedIndex = foundIdx >= 0 ? foundIdx : 0;
    }

    private void RefreshScreenPicker()
    {
        _availableScreens = _boundsProvider.GetAvailableScreens();
        var labels = new List<string>(_availableScreens.Count + 1)
        {
            "Todas las pantallas (salto entre bordes)",
        };
        foreach (var screen in _availableScreens)
        {
            labels.Add(screen.Label);
        }

        _screenPicker.ItemsSource = labels;
        var assigned = _boundsProvider.AssignedScreenIndex;
        _screenPicker.SelectedIndex = assigned is { } idx && idx >= 0 && idx < _availableScreens.Count
            ? idx + 1
            : 0;
    }

    private void OnScreenSelected()
    {
        if (_populatingUi)
        {
            return;
        }

        var selectedIdx = _screenPicker.SelectedIndex;
        int? assigned = selectedIdx > 0 && selectedIdx <= _availableScreens.Count
            ? _availableScreens[selectedIdx - 1].Index
            : null;

        _boundsProvider.AssignedScreenIndex = assigned;
        _displayPrefs.Save(assigned);

        if (assigned is { } idx && idx < _availableScreens.Count)
        {
            var target = _availableScreens[idx];
            _engine.MoveToBounds(target.Bounds);
            SetStatus($"Pulpo asignado a {target.Label}.", OkBrush);
        }
        else
        {
            SetStatus("Pulpo libre en todas las pantallas (salto en parabola entre bordes).", OkBrush);
        }
    }

    private void PopulateProviders()
    {
        RefreshProviderListLabels();
        _providerPicker.SelectedIndex = 0;
        UpdateSelectedProviderUi();
    }

    private void RefreshProviderListLabels()
    {
        var previousIndex = Math.Max(0, _providerPicker.SelectedIndex);
        var items = _providers.Select(p =>
        {
            var tag = _keys.Has(p.Name) ? " [Conectado]" : string.Empty;
            return $"{FormatName(p.Name)} ({p.Model}){tag}";
        }).ToArray();

        _providerPicker.ItemsSource = items;
        _providerPicker.SelectedIndex = Math.Clamp(previousIndex, 0, Math.Max(0, items.Length - 1));
    }

    private void OnProviderSelected()
    {
        var idx = _providerPicker.SelectedIndex;
        if (idx >= 0 && idx < _providers.Count)
        {
            _selectedProvider = _providers[idx];
            UpdateSelectedProviderUi();
            if (IsVisible && _keys.Has(_selectedProvider.Name))
            {
                _ = LoadModelsAsync();
            }
        }
    }

    private void UpdateSelectedProviderUi()
    {
        var hasKey = _keys.Has(_selectedProvider.Name);
        _providerBadge.Text = hasKey ? "CONECTADO" : "SIN CLAVE";
        _providerBadge.Foreground = hasKey ? OkBrush : QuietBrush;
        _clearKeyButton.IsVisible = _tabAiPanel.IsVisible && hasKey;
        _providerNote.Text = string.IsNullOrWhiteSpace(_selectedProvider.SignupNote)
            ? $"Modelo actual: {_selectedProvider.Model}"
            : _selectedProvider.SignupNote;
        _signupButton.IsVisible = !string.IsNullOrWhiteSpace(_selectedProvider.SignupUrl);
        _keyBox.Watermark = hasKey
            ? "Ya tiene clave guardada — pega otra si quieres reemplazarla"
            : $"Pega aqui tu API key de {FormatName(_selectedProvider.Name)}...";

        SetModelList(new[] { _selectedProvider.Model }, _selectedProvider.Model);
        _modelsHint.Text = hasKey
            ? "Cargando modelos habilitados para tu token..."
            : "Pega un token y pulsa 'Cargar modelos' para ver solo los habilitados.";

        var effortIdx = Array.FindIndex(
            EffortOptions,
            o => string.Equals(o.Value, _selectedProvider.ReasoningEffort ?? string.Empty, StringComparison.OrdinalIgnoreCase));
        _effortPicker.SelectedIndex = effortIdx >= 0 ? effortIdx : 0;
    }

    private void SetModelList(IReadOnlyList<string> models, string? preferredModel, bool strict = false)
    {
        var list = models.Count > 0 ? models.ToList() : new List<string> { _selectedProvider.Model };
        if (!strict &&
            !string.IsNullOrWhiteSpace(preferredModel) &&
            !list.Any(m => string.Equals(m, preferredModel, StringComparison.OrdinalIgnoreCase)))
        {
            list.Insert(0, preferredModel);
        }

        _loadedModels = list;
        _modelPicker.ItemsSource = list;

        var selectedIdx = list.FindIndex(m => string.Equals(m, preferredModel, StringComparison.OrdinalIgnoreCase));
        _modelPicker.SelectedIndex = selectedIdx >= 0 ? selectedIdx : 0;
    }

    private string SelectedModel()
    {
        var idx = _modelPicker.SelectedIndex;
        return idx >= 0 && idx < _loadedModels.Count
            ? _loadedModels[idx]
            : _selectedProvider.Model;
    }

    private string SelectedEffort()
    {
        var idx = _effortPicker.SelectedIndex;
        return idx >= 0 && idx < EffortOptions.Length
            ? EffortOptions[idx].Value
            : string.Empty;
    }

    private async Task LoadModelsAsync()
    {
        var provider = _selectedProvider;
        var candidate = (_keyBox.Text ?? string.Empty).Trim();
        var effectiveKey = candidate.Length > 0 ? candidate : _keys.For(provider.Name);

        if (string.IsNullOrWhiteSpace(effectiveKey))
        {
            _modelsHint.Text = "Introduce o pega primero un token para consultar sus modelos.";
            return;
        }

        _loadingModels?.Cancel();
        var cts = new CancellationTokenSource();
        _loadingModels = cts;

        _loadModelsButton.IsEnabled = false;
        _modelsHint.Text = $"Consultando modelos habilitados en {FormatName(provider.Name)}...";

        try
        {
            var models = await _assistant.ListModelsAsync(provider.Name, effectiveKey, cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(provider, _selectedProvider))
            {
                return;
            }

            if (models.Count == 0)
            {
                _modelsHint.Text = $"No se pudieron listar modelos de {FormatName(provider.Name)} (revisa el token o la red).";
                return;
            }

            SetModelList(models, SelectedModel(), strict: true);
            _modelsHint.Text = $"{models.Count} modelos habilitados para este token.";
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_loadingModels, cts))
            {
                _loadingModels = null;
                _loadModelsButton.IsEnabled = true;
            }
        }
    }

    private void ClearCurrentKey()
    {
        _keys.Save(_selectedProvider.Name, string.Empty);
        RefreshProviderListLabels();
        UpdateSelectedProviderUi();
        SetStatus($"Clave de {FormatName(_selectedProvider.Name)} eliminada.", QuietBrush);
    }

    private void OnKeyBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        _ = SaveOrConnectAsync();
    }

    private async Task SaveOrConnectAsync()
    {
        var provider = _selectedProvider;
        var candidate = (_keyBox.Text ?? string.Empty).Trim();
        var chosenModel = SelectedModel();
        var chosenEffort = SelectedEffort();
        var hasStoredKey = _keys.Has(provider.Name);

        if (candidate.Length == 0 && !hasStoredKey)
        {
            SetStatus("La caja esta vacia. Pega tu token primero.", ErrorBrush);
            _keyBox.Focus();
            return;
        }

        var keyToTest = candidate.Length > 0 ? candidate : _keys.For(provider.Name)!;
        var previousModel = provider.Model;
        var previousEffort = provider.ReasoningEffort;

        provider.Model = chosenModel;
        provider.ReasoningEffort = chosenEffort;

        _checking?.Cancel();
        var cts = new CancellationTokenSource();
        _checking = cts;

        SetBusy(true);
        SetStatus($"Probando {chosenModel} en {FormatName(provider.Name)}...", WorkingBrush);

        AskResult result;
        try
        {
            result = await _assistant.TryKeyAsync(provider.Name, keyToTest, cts.Token);
        }
        catch (OperationCanceledException)
        {
            provider.Model = previousModel;
            provider.ReasoningEffort = previousEffort;
            return;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The key check threw");
            result = AskResult.Unreachable(ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_checking, cts))
            {
                _checking = null;
                SetBusy(false);
            }
        }

        switch (result.Outcome)
        {
            case AskOutcome.Answered:
                if (candidate.Length > 0)
                {
                    _keys.Save(provider.Name, candidate);
                }

                _prefs.Save(provider, chosenModel, chosenEffort);
                _keyBox.Text = string.Empty;
                RefreshProviderListLabels();
                UpdateSelectedProviderUi();
                SetStatus($"Guardado: {FormatName(provider.Name)} · {chosenModel}", OkBrush);
                _logger.LogInformation("Connected to {Provider} using {Model}", provider.Name, chosenModel);
                Hide();
                Configured?.Invoke();
                return;

            case AskOutcome.Unreachable:
                provider.Model = previousModel;
                provider.ReasoningEffort = previousEffort;
                SetStatus($"Error de red/servicio en {FormatName(provider.Name)}: {result.Detail}", ErrorBrush);
                break;

            case AskOutcome.BadRequest:
                provider.Model = previousModel;
                provider.ReasoningEffort = previousEffort;
                SetStatus($"Modelo o esfuerzo rechazado ({chosenModel}): {result.Detail}", ErrorBrush);
                break;

            default:
                provider.Model = previousModel;
                provider.ReasoningEffort = previousEffort;
                SetStatus($"{FormatName(provider.Name)} rechazo la clave: {result.Detail}", ErrorBrush);
                break;
        }

        _keyBox.Focus();
        _keyBox.SelectAll();
    }

    private async Task PasteAsync()
    {
        try
        {
            var clipboard = GetTopLevel(this)?.Clipboard;
            var text = clipboard is null ? null : await clipboard.GetTextAsync();

            if (string.IsNullOrWhiteSpace(text))
            {
                SetStatus("No hay texto en el portapapeles.", ErrorBrush);
                return;
            }

            _keyBox.Text = text.Trim();
            SetStatus(string.Empty, QuietBrush);
            _keyBox.Focus();
            _ = LoadModelsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the clipboard");
            SetStatus("No pude leer el portapapeles.", ErrorBrush);
        }
    }

    private void ToggleReveal()
    {
        var hidden = _keyBox.PasswordChar != ' ';
        _keyBox.PasswordChar = hidden ? ' ' : '•';
        _revealButton.Content = hidden ? "Ocultar" : "Ver";
    }

    private void UpdateLengthHint()
    {
        var length = (_keyBox.Text ?? string.Empty).Trim().Length;
        _lengthHint.Text = length == 0 ? string.Empty : $"{length} caracteres pegados";
    }

    private void SetBusy(bool busy)
    {
        _connectButton.IsEnabled = !busy;
        _keyBox.IsEnabled = !busy;
        _providerPicker.IsEnabled = !busy;
        _modelPicker.IsEnabled = !busy;
        _effortPicker.IsEnabled = !busy;
        _loadModelsButton.IsEnabled = !busy;
        _connectButton.Content = busy ? "Probando..." : "Guardar IA";
    }

    private void SetStatus(string text, IBrush brush)
    {
        _status.Text = text;
        _status.Foreground = brush;
    }

    private void OpenSignup()
    {
        if (string.IsNullOrWhiteSpace(_selectedProvider.SignupUrl))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(_selectedProvider.SignupUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not open {Url}", _selectedProvider.SignupUrl);
            SetStatus($"Abre a mano: {_selectedProvider.SignupUrl}", ErrorBrush);
        }
    }

    private static string FormatName(string name) =>
        string.IsNullOrEmpty(name) ? name : char.ToUpperInvariant(name[0]) + name[1..];
}
