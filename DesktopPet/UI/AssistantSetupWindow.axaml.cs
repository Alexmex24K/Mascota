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
using DesktopPet.Services;
using Microsoft.Extensions.Logging;

namespace DesktopPet.UI;

/// <summary>
/// Pixel-art configuration panel for managing API tokens, querying only the models enabled for
/// that token via <c>GET /models</c>, and calibrating thinking effort (<c>reasoning_effort</c>:
/// default / none / low / medium / high).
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

    private readonly AssistantService _assistant;
    private readonly ApiKeyStore _keys;
    private readonly AssistantPrefsStore _prefs;
    private readonly DisplayPrefsStore _displayPrefs;
    private readonly AvaloniaScreenBoundsProvider _boundsProvider;
    private readonly PetEngineService _engine;
    private readonly IReadOnlyList<AssistantProviderSettings> _providers;
    private readonly ILogger<AssistantSetupWindow> _logger;

    private ComboBox _providerPicker = null!;
    private TextBlock _providerNote = null!;
    private TextBlock _providerBadge = null!;
    private TextBox _keyBox = null!;
    private ComboBox _modelPicker = null!;
    private Button _loadModelsButton = null!;
    private TextBlock _modelsHint = null!;
    private ComboBox _effortPicker = null!;
    private ComboBox _screenPicker = null!;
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
    private bool _populatingScreens;

    /// <summary>Raised once a key/model configuration has been proven and stored.</summary>
    public event Action? Configured;

    public AssistantSetupWindow(
        AssistantService assistant,
        ApiKeyStore keys,
        AssistantPrefsStore prefs,
        DisplayPrefsStore displayPrefs,
        AvaloniaScreenBoundsProvider boundsProvider,
        PetEngineService engine,
        IConfigurationService config,
        ILogger<AssistantSetupWindow> logger)
    {
        _assistant = assistant;
        _keys = keys;
        _prefs = prefs;
        _displayPrefs = displayPrefs;
        _boundsProvider = boundsProvider;
        _engine = engine;
        _logger = logger;
        _providers = config.Settings.Assistant.Providers.Length > 0
            ? config.Settings.Assistant.Providers
            : new[] { new AssistantProviderSettings { Name = "groq", SignupUrl = "https://console.groq.com/keys" } };
        _selectedProvider = _providers[0];

        InitializeComponent();

        _providerPicker = this.FindControl<ComboBox>("ProviderPicker")!;
        _providerNote = this.FindControl<TextBlock>("ProviderNote")!;
        _providerBadge = this.FindControl<TextBlock>("ProviderBadge")!;
        _keyBox = this.FindControl<TextBox>("KeyBox")!;
        _modelPicker = this.FindControl<ComboBox>("ModelPicker")!;
        _loadModelsButton = this.FindControl<Button>("LoadModelsButton")!;
        _modelsHint = this.FindControl<TextBlock>("ModelsHint")!;
        _effortPicker = this.FindControl<ComboBox>("EffortPicker")!;
        _screenPicker = this.FindControl<ComboBox>("ScreenPicker")!;
        _status = this.FindControl<TextBlock>("StatusText")!;
        _connectButton = this.FindControl<Button>("ConnectButton")!;
        _clearKeyButton = this.FindControl<Button>("ClearKeyButton")!;
        _signupButton = this.FindControl<Button>("SignupButton")!;
        _revealButton = this.FindControl<Button>("RevealButton")!;
        _lengthHint = this.FindControl<TextBlock>("LengthHint")!;

        _effortPicker.ItemsSource = EffortOptions.Select(o => o.Label).ToArray();
        _screenPicker.SelectionChanged += (_, _) => OnScreenSelected();

        PopulateProviders();
        _providerPicker.SelectionChanged += (_, _) => OnProviderSelected();

        _connectButton.Click += (_, _) => _ = SaveOrConnectAsync();
        _clearKeyButton.Click += (_, _) => ClearCurrentKey();
        _loadModelsButton.Click += (_, _) => _ = LoadModelsAsync();
        this.FindControl<Button>("PasteButton")!.Click += (_, _) => _ = PasteAsync();
        _revealButton.Click += (_, _) => ToggleReveal();
        _keyBox.TextChanged += (_, _) => UpdateLengthHint();

        Activated += (_, _) => _keyBox.Focus();
        _signupButton.Click += (_, _) => OpenSignup();
        this.FindControl<Button>("LaterButton")!.Click += (_, _) => Hide();
        _keyBox.KeyDown += OnKeyBoxKeyDown;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Hide();
            }
        };

        this.FindControl<Border>("DragHandle")!.PointerPressed += (_, e) => BeginMoveDrag(e);
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    public void ShowSetup()
    {
        RefreshProviderListLabels();
        RefreshScreenPicker();
        _keyBox.Text = string.Empty;
        _lengthHint.Text = string.Empty;
        SetStatus(string.Empty, QuietBrush);
        UpdateSelectedProviderUi();
        Show();
        Activate();
        _keyBox.Focus();

        if (_keys.Has(_selectedProvider.Name))
        {
            _ = LoadModelsAsync();
        }
    }

    private void RefreshScreenPicker()
    {
        _populatingScreens = true;
        try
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
        finally
        {
            _populatingScreens = false;
        }
    }

    private void OnScreenSelected()
    {
        if (_populatingScreens)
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
        _clearKeyButton.IsVisible = hasKey;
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

        // Apply chosen calibration so TryKeyAsync validates the exact model + effort combination.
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

            // Automatically fetch only the models enabled for the pasted token.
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
        _connectButton.Content = busy ? "Probando..." : "Guardar";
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
