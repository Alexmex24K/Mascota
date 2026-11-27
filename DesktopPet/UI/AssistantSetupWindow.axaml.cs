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
using Microsoft.Extensions.Logging;

namespace DesktopPet.UI;

/// <summary>
/// Pixel-art configuration panel for managing API tokens across any configured OpenAI-compatible
/// provider (Groq, Gemini, OpenRouter, Cerebras, Mistral). Every key is tested with a real request
/// before being saved to the gitignored <c>Config/ai-keys.json</c>.
/// </summary>
public partial class AssistantSetupWindow : Window
{
    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x8F, 0xB1));
    private static readonly IBrush WorkingBrush = PixelArtFrame.IceBlueBrush;
    private static readonly IBrush OkBrush = PixelArtFrame.IceBlueBrush;
    private static readonly IBrush QuietBrush = PixelArtFrame.PurpleBrush;

    private readonly AssistantService _assistant;
    private readonly ApiKeyStore _keys;
    private readonly IReadOnlyList<AssistantProviderSettings> _providers;
    private readonly ILogger<AssistantSetupWindow> _logger;

    private ComboBox _providerPicker = null!;
    private TextBlock _providerNote = null!;
    private TextBlock _providerBadge = null!;
    private TextBox _keyBox = null!;
    private TextBlock _status = null!;
    private Button _connectButton = null!;
    private Button _clearKeyButton = null!;
    private Button _signupButton = null!;
    private Button _revealButton = null!;
    private TextBlock _lengthHint = null!;
    private CancellationTokenSource? _checking;

    private AssistantProviderSettings _selectedProvider;

    /// <summary>Raised once a key has been proven to work and stored.</summary>
    public event Action? Configured;

    public AssistantSetupWindow(
        AssistantService assistant,
        ApiKeyStore keys,
        IConfigurationService config,
        ILogger<AssistantSetupWindow> logger)
    {
        _assistant = assistant;
        _keys = keys;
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
        _status = this.FindControl<TextBlock>("StatusText")!;
        _connectButton = this.FindControl<Button>("ConnectButton")!;
        _clearKeyButton = this.FindControl<Button>("ClearKeyButton")!;
        _signupButton = this.FindControl<Button>("SignupButton")!;
        _revealButton = this.FindControl<Button>("RevealButton")!;
        _lengthHint = this.FindControl<TextBlock>("LengthHint")!;

        PopulateProviders();
        _providerPicker.SelectionChanged += (_, _) => OnProviderSelected();

        _connectButton.Click += (_, _) => _ = ConnectAsync();
        _clearKeyButton.Click += (_, _) => ClearCurrentKey();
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
        _keyBox.Text = string.Empty;
        _lengthHint.Text = string.Empty;
        SetStatus(string.Empty, QuietBrush);
        UpdateSelectedProviderUi();
        Show();
        Activate();
        _keyBox.Focus();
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
        }
    }

    private void UpdateSelectedProviderUi()
    {
        var hasKey = _keys.Has(_selectedProvider.Name);
        _providerBadge.Text = hasKey ? "CONECTADO" : "SIN CLAVE";
        _providerBadge.Foreground = hasKey ? OkBrush : QuietBrush;
        _clearKeyButton.IsVisible = hasKey;
        _providerNote.Text = string.IsNullOrWhiteSpace(_selectedProvider.SignupNote)
            ? $"Modelo: {_selectedProvider.Model}"
            : $"{_selectedProvider.SignupNote} (Modelo: {_selectedProvider.Model})";
        _signupButton.IsVisible = !string.IsNullOrWhiteSpace(_selectedProvider.SignupUrl);
        _keyBox.Watermark = hasKey
            ? "Ya tiene clave guardada — pega otra para reemplazarla"
            : $"Pega aqui tu API key de {FormatName(_selectedProvider.Name)}...";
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
        _ = ConnectAsync();
    }

    private async Task ConnectAsync()
    {
        var candidate = (_keyBox.Text ?? string.Empty).Trim();
        var provider = _selectedProvider;

        if (candidate.Length == 0)
        {
            SetStatus("La caja esta vacia. Usa el boton Pegar.", ErrorBrush);
            _keyBox.Focus();
            return;
        }

        _checking?.Cancel();
        var cts = new CancellationTokenSource();
        _checking = cts;

        SetBusy(true);
        SetStatus($"Comprobando clave en {FormatName(provider.Name)}...", WorkingBrush);

        AskResult result;
        try
        {
            result = await _assistant.TryKeyAsync(provider.Name, candidate, cts.Token);
        }
        catch (OperationCanceledException)
        {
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
                _keys.Save(provider.Name, candidate);
                _keyBox.Text = string.Empty;
                RefreshProviderListLabels();
                UpdateSelectedProviderUi();
                SetStatus($"Conectado a {FormatName(provider.Name)}.", OkBrush);
                _logger.LogInformation("Connected to {Provider}", provider.Name);
                Hide();
                Configured?.Invoke();
                return;

            case AskOutcome.Unreachable:
                SetStatus($"No pude contactar con {FormatName(provider.Name)}. Revisa la conexion.", ErrorBrush);
                break;

            case AskOutcome.BadRequest:
                SetStatus($"La clave sirve, pero el modelo '{provider.Model}' no respondio. Revisa settings.json.", ErrorBrush);
                break;

            default:
                SetStatus($"{FormatName(provider.Name)} rechazo esa clave. Copiala de nuevo y reintenta.", ErrorBrush);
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
