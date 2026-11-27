using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using DesktopPet.Core.Assistant;

namespace DesktopPet.UI;

/// <summary>
/// The transcript: every question and the answer it got, newest first.
///
/// The one window in the app that behaves like an ordinary window — it is something the user
/// deliberately opens, reads and closes, so it takes focus, sits centred and scrolls, rather than
/// hiding from Alt+Tab and dodging the pointer like the ambient surfaces do.
/// </summary>
public partial class AssistantHistoryWindow : Window
{
    private static readonly IBrush QuestionBrush = new SolidColorBrush(Color.FromRgb(0xCD, 0xE1, 0xFF));
    private static readonly IBrush AnswerBrush = new SolidColorBrush(Color.FromRgb(0xF1, 0xF0, 0xFD));
    private static readonly IBrush StampBrush = new SolidColorBrush(Color.FromRgb(0x8E, 0x57, 0xAA));
    private static readonly IBrush CardBrush = new SolidColorBrush(Color.FromRgb(0x17, 0x13, 0x24));
    private static readonly IBrush CardBorderBrush = new SolidColorBrush(Color.FromRgb(0x35, 0x28, 0x52));

    private readonly ConversationStore _store;
    private readonly StackPanel _entries;
    private readonly TextBlock _emptyLabel;

    public AssistantHistoryWindow(AssistantService assistant)
    {
        _store = assistant.History;

        InitializeComponent();

        _entries = this.FindControl<StackPanel>("EntriesPanel")!;
        _emptyLabel = this.FindControl<TextBlock>("EmptyLabel")!;

        this.FindControl<Button>("CloseButton")!.Click += (_, _) => Hide();
        this.FindControl<Button>("ClearButton")!.Click += (_, _) =>
        {
            _store.Clear();
            Rebuild();
        };
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    /// <summary>Rebuilds from the store and brings the window forward.</summary>
    public void ShowHistory()
    {
        Rebuild();
        Show();
        Activate();
    }

    private void Rebuild()
    {
        _entries.Children.Clear();

        var turns = _store.All;
        _emptyLabel.IsVisible = turns.Count == 0;

        // Walk backwards so the newest exchange is at the top, pairing each question with the
        // answer that followed it. A question whose answer never arrived is not stored, so an
        // unpaired user turn here would be a bug rather than a normal state.
        for (var i = turns.Count - 1; i >= 0; i--)
        {
            if (turns[i].Role != ChatTurn.Assistant)
            {
                continue;
            }

            var question = i > 0 && turns[i - 1].Role == ChatTurn.User ? turns[i - 1].Content : "(pregunta no registrada)";
            _entries.Children.Add(BuildCard(question, turns[i].Content, turns[i].TimestampUtc));
            i--;
        }
    }

    private static Border BuildCard(string question, string answer, DateTime timestampUtc)
    {
        var stack = new StackPanel { Spacing = 6 };

        stack.Children.Add(new TextBlock
        {
            Text = timestampUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm"),
            FontFamily = new FontFamily("Consolas"),
            FontSize = 10,
            Foreground = StampBrush,
        });

        stack.Children.Add(new TextBlock
        {
            Text = question,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            FontWeight = FontWeight.Bold,
            Foreground = QuestionBrush,
            TextWrapping = TextWrapping.Wrap,
        });

        stack.Children.Add(new TextBlock
        {
            Text = answer,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            Foreground = AnswerBrush,
            TextWrapping = TextWrapping.Wrap,
        });

        return new Border
        {
            Background = CardBrush,
            BorderBrush = CardBorderBrush,
            BorderThickness = new Thickness(2),
            Padding = new Thickness(12, 10),
            Child = stack,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
    }
}
