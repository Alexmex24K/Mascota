using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using DesktopPet.Core.Actions;

namespace DesktopPet.UI;

/// <summary>
/// Compact 2px pixel-art confirmation dialog shown before any Level-2 desktop action (cloud upload,
/// file write/copy/move, screen lock, or opt-in CLI command). Always defaults safely to Cancel.
/// </summary>
public partial class ActionConfirmWindow : Window
{
    private readonly TextBlock _titleText;
    private readonly TextBlock _detailText;
    private TaskCompletionSource<bool>? _pending;

    public ActionConfirmWindow()
    {
        InitializeComponent();

        _titleText = this.FindControl<TextBlock>("TitleText")!;
        _detailText = this.FindControl<TextBlock>("DetailText")!;

        this.FindControl<Button>("ConfirmButton")!.Click += (_, _) => Resolve(true);
        this.FindControl<Button>("CancelButton")!.Click += (_, _) => Resolve(false);
        this.FindControl<Border>("DragHandle")!.PointerPressed += (_, e) => BeginMoveDrag(e);

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Resolve(false);
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Resolve(true);
            }
        };

        Closing += (_, e) =>
        {
            e.Cancel = true;
            Resolve(false);
        };
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    public Task<bool> ConfirmAsync(ActionConfirmationRequest request)
    {
        _pending?.TrySetResult(false);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending = tcs;

        _titleText.Text = request.Title;
        _detailText.Text = request.Detail;

        Show();
        Activate();
        this.FindControl<Button>("CancelButton")!.Focus();

        return tcs.Task;
    }

    private void Resolve(bool approved)
    {
        Hide();
        var tcs = _pending;
        _pending = null;
        tcs?.TrySetResult(approved);
    }
}
