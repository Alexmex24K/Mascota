using System;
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
/// Signing in to Groq, and the only way the assistant ever gets a key.
///
/// The key is never taken on trust: pressing Connect spends one real request on it, and the
/// window only closes once the service has actually answered. A key that is mistyped, revoked, or
/// copied from the wrong provider is indistinguishable from a good one until something tries it,
/// and finding that out here — with the field still on screen — beats finding out later as an
/// unexplained failure in a bubble.
///
/// The window has no system title bar, so dragging is wired to the header strip by hand.
/// </summary>
public partial class AssistantSetupWindow : Window
{
    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.FromRgb(0xe8, 0x8a, 0xa9));
    private static readonly IBrush WorkingBrush = new SolidColorBrush(Color.FromRgb(0x9d, 0xc4, 0xea));
    private static readonly IBrush QuietBrush = new SolidColorBrush(Color.FromRgb(0xa8, 0x94, 0xbe));

    private readonly AssistantService _assistant;
    private readonly ApiKeyStore _keys;
    private readonly AssistantProviderSettings _provider;
    private readonly ILogger<AssistantSetupWindow> _logger;

    private TextBox _keyBox = null!;
    private TextBlock _status = null!;
    private Button _connectButton = null!;
    private Button _signupButton = null!;
    private Button _revealButton = null!;
    private TextBlock _lengthHint = null!;
    private CancellationTokenSource? _checking;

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
        _provider = config.Settings.Assistant.Providers.FirstOrDefault() ?? new AssistantProviderSettings { Name = "groq" };

        InitializeComponent();

        _keyBox = this.FindControl<TextBox>("KeyBox")!;
        _status = this.FindControl<TextBlock>("StatusText")!;
        _connectButton = this.FindControl<Button>("ConnectButton")!;
        _signupButton = this.FindControl<Button>("SignupButton")!;

        _revealButton = this.FindControl<Button>("RevealButton")!;
        _lengthHint = this.FindControl<TextBlock>("LengthHint")!;

        _connectButton.Click += (_, _) => _ = ConnectAsync();
        this.FindControl<Button>("PasteButton")!.Click += (_, _) => _ = PasteAsync();
        _revealButton.Click += (_, _) => ToggleReveal();
        _keyBox.TextChanged += (_, _) => UpdateLengthHint();

        // Coming back from the browser, the first click on an unfocused window only activates it
        // — the caret never lands, and the Ctrl+V that follows goes wherever the focus actually
        // was. Putting the caret back on activation makes that first paste work.
        Activated += (_, _) => _keyBox.Focus();
        _signupButton.Click += (_, _) => OpenSignup();
        this.FindControl<Button>("LaterButton")!.Click += (_, _) => Hide();
        _keyBox.KeyDown += OnKeyBoxKeyDown;

        // No system chrome means no drag for free; the header strip stands in for the title bar.
        this.FindControl<Border>("DragHandle")!.PointerPressed += (_, e) => BeginMoveDrag(e);
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    public void ShowSetup()
    {
        _keyBox.Text = string.Empty;
        _lengthHint.Text = string.Empty;
        SetStatus(string.Empty, QuietBrush);
        Show();
        Activate();
        _keyBox.Focus();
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
        SetStatus("Comprobando la clave...", WorkingBrush);

        AskResult result;
        try
        {
            result = await _assistant.TryKeyAsync(_provider.Name, candidate, cts.Token);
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
                // Proven before it is stored, so nothing is ever saved that cannot answer.
                _keys.Save(_provider.Name, candidate);
                _keyBox.Text = string.Empty;
                SetStatus(string.Empty, QuietBrush);
                _logger.LogInformation("Connected to {Provider}", _provider.Name);
                Hide();
                Configured?.Invoke();
                return;

            case AskOutcome.Unreachable:
                // Worth separating from a refusal: the key may be perfectly good and the network
                // simply down, and telling someone their key is wrong when it is not sends them
                // off to generate another one for no reason.
                SetStatus("No pude contactar con Groq. Revisa la conexion y prueba otra vez.", ErrorBrush);
                break;

            case AskOutcome.BadRequest:
                // The key is fine; the app asked for something Groq will not serve. Saying "bad
                // key" here would be a lie that costs the user a trip to generate a new one.
                SetStatus("La clave sirve, pero el modelo configurado no responde. Revisa assistant.providers en settings.json.", ErrorBrush);
                break;

            default:
                SetStatus("Groq rechazo esa clave. Copiala de nuevo desde la web y reintenta.", ErrorBrush);
                break;
        }

        // Deliberately still open: the window's whole job is to end with a working key.
        _keyBox.Focus();
        _keyBox.SelectAll();
    }

    /// <summary>
    /// Reads the clipboard straight into the field. Exists because pasting with the keyboard
    /// depends on the box holding keyboard focus, which it easily does not after a trip out to
    /// the browser to fetch the key — and a paste that silently goes nowhere looks exactly like
    /// an app that refuses to accept the key.
    /// </summary>
    private async Task PasteAsync()
    {
        try
        {
            var clipboard = GetTopLevel(this)?.Clipboard;
            var text = clipboard is null ? null : await clipboard.GetTextAsync();

            if (string.IsNullOrWhiteSpace(text))
            {
                SetStatus("No hay texto en el portapapeles. Copia la clave desde la web de Groq.", ErrorBrush);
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

    /// <summary>
    /// Shows or hides the key. Masking is the right default, but it makes a failed paste look
    /// identical to an empty box, so being able to look is what turns "it will not connect" into
    /// something the user can actually diagnose.
    /// </summary>
    private void ToggleReveal()
    {
        var hidden = _keyBox.PasswordChar != ' ';
        _keyBox.PasswordChar = hidden ? ' ' : '•';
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
        _connectButton.Content = busy ? "Comprobando" : "Conectar";
    }

    private void SetStatus(string text, IBrush brush)
    {
        _status.Text = text;
        _status.Foreground = brush;
    }

    private void OpenSignup()
    {
        try
        {
            Process.Start(new ProcessStartInfo(_provider.SignupUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not open {Url}", _provider.SignupUrl);
            SetStatus($"Abre a mano: {_provider.SignupUrl}", ErrorBrush);
        }
    }
}
