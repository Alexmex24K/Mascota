using System;
using System.Collections.Generic;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using DesktopPet.Core.Assistant;
using DesktopPet.Core.Configuration;
using Microsoft.Extensions.Logging;

namespace DesktopPet.UI;

/// <summary>
/// First-run setup for the assistant, shown the first time the chat slot is used with no key
/// anywhere. The app cannot create an account — that only happens on the provider's own site — so
/// this does the two things it can: send the user to the right page, and take the key they come
/// back with, writing it to the gitignored file so it never has to be pasted into a JSON by hand.
///
/// Each provider is listed with what signing up actually costs, because "Gemini, Groq, Mistral"
/// means nothing to someone who has not researched them, and the differences that matter here —
/// one wants only an email, another a phone number, a third trains on what you send — are exactly
/// the ones a bare list hides.
/// </summary>
public partial class AssistantSetupWindow : Window
{
    private static readonly IBrush CardBrush = new SolidColorBrush(Color.FromRgb(0x2a, 0x1a, 0x40));
    private static readonly IBrush OkBrush = new SolidColorBrush(Color.FromRgb(0x9d, 0xc4, 0xea));

    private readonly ApiKeyStore _keys;
    private readonly AssistantSettings _settings;
    private readonly ILogger<AssistantSetupWindow> _logger;
    private readonly Dictionary<string, TextBox> _boxes = new(StringComparer.OrdinalIgnoreCase);

    private TextBlock _status = null!;

    /// <summary>Raised when at least one key was saved, so the caller can go straight on to asking.</summary>
    public event Action? Configured;

    public AssistantSetupWindow(ApiKeyStore keys, IConfigurationService config, ILogger<AssistantSetupWindow> logger)
    {
        _keys = keys;
        _settings = config.Settings.Assistant;
        _logger = logger;

        InitializeComponent();

        _status = this.FindControl<TextBlock>("StatusText")!;
        this.FindControl<Button>("LaterButton")!.Click += (_, _) => Hide();
        this.FindControl<Button>("SaveButton")!.Click += (_, _) => Save();

        BuildRows();
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    public void ShowSetup()
    {
        foreach (var (name, box) in _boxes)
        {
            // Never put an existing key back into a visible field. The point of showing the state
            // is to say whether one is set, not to hand it back out.
            box.Text = string.Empty;
            box.Watermark = _keys.Has(name) ? "ya hay una clave guardada — escribe otra para cambiarla" : "pega aqui la clave";
        }

        _status.Text = string.Empty;
        Show();
        Activate();
    }

    private void BuildRows()
    {
        var panel = this.FindControl<StackPanel>("ProvidersPanel")!;

        foreach (var provider in _settings.Providers)
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            header.Children.Add(new TextBlock
            {
                Classes = { "name" },
                Text = provider.Name,
                VerticalAlignment = VerticalAlignment.Center,
            });

            if (_keys.Has(provider.Name))
            {
                header.Children.Add(new TextBlock
                {
                    Classes = { "p" },
                    Text = "· configurado",
                    Foreground = OkBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }

            var note = new TextBlock { Classes = { "p" }, Text = provider.SignupNote };

            var box = new TextBox { Classes = { "key" } };
            _boxes[provider.Name] = box;

            var getButton = new Button { Classes = { "get" }, Content = "Obtener" };
            var url = provider.SignupUrl;
            getButton.Click += (_, _) => OpenInBrowser(url);
            getButton.IsEnabled = url.Length > 0;

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 6, 0, 0) };
            Grid.SetColumn(box, 0);
            Grid.SetColumn(getButton, 1);
            getButton.Margin = new Thickness(8, 0, 0, 0);
            row.Children.Add(box);
            row.Children.Add(getButton);

            var stack = new StackPanel { Spacing = 2 };
            stack.Children.Add(header);
            stack.Children.Add(note);
            stack.Children.Add(row);

            panel.Children.Add(new Border
            {
                Background = CardBrush,
                Padding = new Thickness(12, 10),
                Child = stack,
            });
        }
    }

    private void Save()
    {
        var saved = 0;

        foreach (var (name, box) in _boxes)
        {
            var value = (box.Text ?? string.Empty).Trim();
            if (value.Length == 0)
            {
                continue;
            }

            _keys.Save(name, value);
            box.Text = string.Empty;
            saved++;
        }

        if (saved == 0)
        {
            _status.Text = "No pegaste ninguna clave.";
            return;
        }

        _logger.LogInformation("Setup saved {Count} key(s)", saved);
        Hide();
        Configured?.Invoke();
    }

    private void OpenInBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not open {Url}", url);
            _status.Text = "No pude abrir el navegador. Copia la direccion del ajuste signupUrl.";
        }
    }
}
