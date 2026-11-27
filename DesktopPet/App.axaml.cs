using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using DesktopPet.Core.Assistant;
using System.Net.Http;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using DesktopPet.Core.Animation;
using DesktopPet.Core.Audio;
using DesktopPet.Core.Behaviour;
using DesktopPet.Core.Configuration;
using DesktopPet.Core.Input;
using DesktopPet.Core.Media;
using DesktopPet.Core.Particles;
using DesktopPet.Core.Physics;
using DesktopPet.Core.StateMachine;
using DesktopPet.Core.StateMachine.States;
using DesktopPet.Helpers;
using DesktopPet.Services;
using DesktopPet.UI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;

namespace DesktopPet;

/// <summary>
/// Composition root. Builds the DI container, wires every Core subsystem
/// together into a single <see cref="PetEngineService"/>, and hands the
/// resolved <see cref="MainWindow"/> to Avalonia's desktop lifetime.
/// </summary>
public partial class App : Application
{
    private ServiceProvider? _serviceProvider;
    private readonly LoggingLevelSwitch _levelSwitch = new(Serilog.Events.LogEventLevel.Information);

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var services = new ServiceCollection();
        ConfigureServices(services);
        _serviceProvider = services.BuildServiceProvider();

        var config = _serviceProvider.GetRequiredService<IConfigurationService>();
        config.Load();
        if (config.Settings.DebugMode)
        {
            _levelSwitch.MinimumLevel = Serilog.Events.LogEventLevel.Debug;
        }

        // Force creation now so any load-time exceptions surface before the window opens.
        _serviceProvider.GetRequiredService<SpriteAtlas>();
        _serviceProvider.GetRequiredService<PetStateMachine>();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
            desktop.MainWindow = mainWindow;

            // A second, independent always-on-top window for the "now playing" bubble — shown
            // and hidden on its own schedule, never the app's main window.
            _serviceProvider.GetRequiredService<MusicBubbleWindow>().Show();

            SetupTrayIcon(mainWindow);
            SetupFunctionsDrawer();

            if (desktop.Args?.Any(a => string.Equals(a, "--demo", StringComparison.OrdinalIgnoreCase)) == true)
            {
                _ = RunGuidedDemoAsync();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Built-in visual walkthrough (<c>DesktopPet.exe --demo</c>) that showcases every UI surface
    /// and particle effect one by one on screen so the user can watch without touching the mouse.
    /// </summary>
    private async System.Threading.Tasks.Task RunGuidedDemoAsync()
    {
        var drawer = _serviceProvider!.GetRequiredService<FunctionsDrawerWindow>();
        var music = _serviceProvider!.GetRequiredService<MusicBubbleWindow>();
        var bubble = _serviceProvider!.GetRequiredService<AssistantBubbleWindow>();
        var history = _serviceProvider!.GetRequiredService<AssistantHistoryWindow>();
        var engine = _serviceProvider!.GetRequiredService<PetEngineService>();

        // 1. Drawer bar + 16x16 icons
        await System.Threading.Tasks.Task.Delay(1200);
        drawer.OpenDrawer();

        // 2. House flyout menu
        await System.Threading.Tasks.Task.Delay(2500);
        drawer.OpenHouseMenu();

        // 3. Switch to Ask input (proves House menu closes with zero overlap)
        await System.Threading.Tasks.Task.Delay(3000);
        drawer.TriggerAsk();

        // 4. Switch to History window (proves Ask input collapses cleanly)
        await System.Threading.Tasks.Task.Delay(3000);
        drawer.TriggerHistory();

        await System.Threading.Tasks.Task.Delay(2800);
        history.Hide();

        // 5. Now-Playing music bubble
        await System.Threading.Tasks.Task.Delay(600);
        music.ShowDemoTrack(new MediaTrackInfo("Octopus's Garden", "The Beatles", "Abbey Road", null));

        // 6. Assistant dialog bubble (proves music bubble retracts without overlapping)
        await System.Threading.Tasks.Task.Delay(3500);
        bubble.Show(new AssistantAnswer(
            Ok: true,
            Text: "Los pulpos tienen tres corazones y sangre azul basada en cobre. Este bocadillo comparte la cuadricula exacta de 2px del sprite.",
            ProviderName: "demo",
            Question: "pulpos",
            VerifiedLink: new AnswerLink("https://www.nationalgeographic.com", "Abrir nationalgeographic.com en el navegador"),
            LinkWasVerified: true));

        // 7. Pixel-art water splash & rising bubbles (Hiding -> Emerging)
        await System.Threading.Tasks.Task.Delay(4500);
        bubble.Dismiss();
        await System.Threading.Tasks.Task.Delay(600);
        engine.StateMachine.ForceTransition(PetStateId.Hiding, new StateParameters { Duration = double.MaxValue });
        await System.Threading.Tasks.Task.Delay(2600);
        engine.StateMachine.ForceTransition(PetStateId.Emerging);
    }

    /// <summary>
    /// The pet window and the music bubble window are both intentionally hidden from
    /// Alt+Tab and the taskbar (see Win32WindowInterop.HideFromAltTab), which also drops
    /// them out of Task Manager's "Apps" list. The tray icon is the one always-visible,
    /// always-reachable place left to quit the app.
    /// </summary>
    private void SetupTrayIcon(MainWindow mainWindow)
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Sprites", "tray_icon.ico");
        var logger = _serviceProvider!.GetRequiredService<ILogger<App>>();

        // A missing or unreadable .ico used to take the whole app down: this runs during startup,
        // so the exception from WindowIcon escaped into OnFrameworkInitializationCompleted and the
        // process died before the pet was ever drawn. That is a bad trade — the tray icon is a
        // convenience, the pet is the app — and it actually happened, because the single-file
        // bundler was swallowing the .ico into the exe (see DesktopPet.csproj). Losing the tray
        // icon leaves the right-click Exit on the pet itself as the way out.
        if (!File.Exists(iconPath))
        {
            logger.LogWarning(
                "Tray icon file not found at {IconPath}; running without a tray icon. Right-click the pet to exit.",
                iconPath);
            return;
        }

        WindowIcon icon;
        try
        {
            icon = new WindowIcon(iconPath);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Tray icon could not be loaded from {IconPath}; running without a tray icon. Right-click the pet to exit.",
                iconPath);
            return;
        }

        var exitItem = new NativeMenuItem(SystemLanguage.ExitLabel);
        exitItem.Click += (_, _) => mainWindow.RequestExit();

        var trayIcon = new TrayIcon
        {
            Icon = icon,
            ToolTipText = "DesktopPet",
            Menu = new NativeMenu { Items = { exitItem } },
            IsVisible = true,
        };

        TrayIcon.SetIcons(this, new TrayIcons { trayIcon });
    }

    /// <summary>
    /// A third always-on-top window, hanging off-screen above the top edge until the cursor
    /// taps top-center twice (<see cref="ITopEdgeGestureWatcher"/>) slides it down — same
    /// "always open at the OS level, animate content/position instead of Show()/Hide()"
    /// approach as the tray icon's sibling windows.
    /// </summary>
    private void SetupFunctionsDrawer()
    {
        var drawer = _serviceProvider!.GetRequiredService<FunctionsDrawerWindow>();
        drawer.Show();

        // assistant.enabled = false means the feature is off, not hidden: none of its windows are
        // created, nothing subscribes to the ask slot (the drawer hides that button for the same
        // reason), and so no assistant request can be made at all. History stays reachable —
        // turning the assistant off should not take away answers already given.
        if (_serviceProvider!.GetRequiredService<IConfigurationService>().Settings.Assistant.Enabled)
        {
            // The prompt panel and the answer bubble are both always-open-at-the-OS-level windows,
            // parked off-screen until wanted, same as the drawer itself.
            var input = _serviceProvider!.GetRequiredService<AssistantInputWindow>();
            var bubble = _serviceProvider!.GetRequiredService<AssistantBubbleWindow>();
            input.Show();
            bubble.Show();

            var assistant = _serviceProvider!.GetRequiredService<AssistantService>();
            var setup = _serviceProvider!.GetRequiredService<AssistantSetupWindow>();

            var history = _serviceProvider!.GetRequiredService<AssistantHistoryWindow>();

            // Clicking any other drawer option closes sibling panels so two menus never stack on
            // top of each other beneath the bar.
            drawer.HouseOpening += () =>
            {
                input.Collapse();
                if (setup.IsVisible)
                {
                    setup.Hide();
                }
            };

            drawer.DrawerClosing += () => input.Collapse();

            // Asking with no key would only ever produce the same "configure me" bubble, so the very
            // first use goes to setup instead — and straight on to the prompt box once a key is in.
            setup.Configured += input.Open;
            drawer.AskRequested += () =>
            {
                if (history.IsVisible)
                {
                    history.Hide();
                }

                if (assistant.IsUsable)
                {
                    input.Open();
                }
                else
                {
                    setup.ShowSetup();
                }
            };
            input.Answered += bubble.Show;

            drawer.HistoryRequested += () =>
            {
                input.Collapse();
                if (setup.IsVisible)
                {
                    setup.Hide();
                }

                history.ShowHistory();
            };
        }
        else
        {
            drawer.HistoryRequested += () => _serviceProvider!.GetRequiredService<AssistantHistoryWindow>().ShowHistory();
        }

        var gestureWatcher = _serviceProvider!.GetRequiredService<ITopEdgeGestureWatcher>();

        // Both of these arrive on the hook's own thread (deliberately — see the watcher), so the
        // drawer work has to be handed back to the UI thread rather than run in place.
        gestureWatcher.DoubleTappedTopEdge += () => Dispatcher.UIThread.Post(drawer.Toggle);
        gestureWatcher.LeftButtonPressed += (x, y) =>
            Dispatcher.UIThread.Post(() => drawer.NotifyGlobalClick(x, y));
        gestureWatcher.Start();
    }

    private void ConfigureServices(ServiceCollection services)
    {
        var logDirectory = System.IO.Path.Combine(AppContext.BaseDirectory, "Logs");
        var serilogLogger = new LoggerConfiguration()
            .MinimumLevel.ControlledBy(_levelSwitch)
            .WriteTo.File(
                System.IO.Path.Combine(logDirectory, "desktoppet-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7)
            .Enrich.FromLogContext()
            .CreateLogger();

        services.AddLogging(builder => builder.AddSerilog(serilogLogger, dispose: true));

        // Configuration
        services.AddSingleton<IConfigurationService, ConfigurationService>();

        // Animation
        services.AddSingleton<SpriteAtlasLoader>();
        services.AddSingleton(sp =>
        {
            var loader = sp.GetRequiredService<SpriteAtlasLoader>();
            var config = sp.GetRequiredService<IConfigurationService>();
            return loader.Load(config.Animations);
        });
        services.AddSingleton<IAnimationController, AnimationController>();
        services.AddSingleton<LivingMotionAnimator>();

        // Physics
        services.AddSingleton<PhysicsBody>();
        services.AddSingleton<IPhysicsSimulator, PhysicsSimulator>();

        // Particles / Audio / Input
        services.AddSingleton<Random>();
        services.AddSingleton<IParticleSystem, ParticleSystem>();
        services.AddSingleton<IAudioService, NullAudioService>();
        services.AddSingleton<ICursorTracker, Win32CursorTracker>();
        services.AddSingleton<ITopEdgeGestureWatcher, Win32TopEdgeGestureWatcher>();

        // State machine
        services.AddSingleton<IPetState, IdleState>();
        services.AddSingleton<IPetState, IdleAltState>();
        services.AddSingleton<IPetState, WalkingState>();
        services.AddSingleton<IPetState, CorneredState>();
        services.AddSingleton<IPetState, JumpingState>();
        services.AddSingleton<IPetState, DivingState>();
        services.AddSingleton<IPetState, EmergingState>();
        services.AddSingleton<IPetState, HidingState>();
        services.AddSingleton<IPetState, SleepingState>();
        services.AddSingleton<IPetState, GoingHomeState>();

        services.AddSingleton(sp => new PetContext
        {
            Body = sp.GetRequiredService<PhysicsBody>(),
            Physics = sp.GetRequiredService<IPhysicsSimulator>(),
            Animation = sp.GetRequiredService<IAnimationController>(),
            Particles = sp.GetRequiredService<IParticleSystem>(),
            Settings = sp.GetRequiredService<IConfigurationService>().Settings,
            Random = sp.GetRequiredService<Random>(),
        });

        services.AddSingleton<PetStateMachine>();
        services.AddSingleton<IBehaviourEngine, BehaviourEngine>();

        // Services / rendering
        services.AddSingleton<AvaloniaScreenBoundsProvider>();
        services.AddSingleton<IScreenBoundsProvider>(sp => sp.GetRequiredService<AvaloniaScreenBoundsProvider>());
        services.AddSingleton<PetEngineService>();
        services.AddSingleton<BubbleCoordinator>();

        services.AddSingleton<MainWindow>();

        // Now-playing bubble. The HttpClient is deliberately a singleton with a long-lived
        // connection pool: the handshake to each catalogue is by far the biggest cost in a
        // lookup (354ms cold against 40ms warm), so it should be paid once per session rather
        // than once per track.
        services.AddSingleton(_ => new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        })
        {
            DefaultRequestHeaders = { { "User-Agent", "DesktopPet/1.0 (+desktop pet now-playing bubble)" } },
        });

        services.AddSingleton<IAlbumArtProvider, DeezerArtProvider>();
        services.AddSingleton<IAlbumArtProvider, ITunesArtProvider>();
        services.AddSingleton<AlbumArtLookup>();

        services.AddSingleton<IMediaInfoService, SystemMediaWatcher>();
        services.AddSingleton<MusicBubbleWindow>();

        // Assistant. Every provider speaks the same OpenAI-shaped protocol, so the list is built
        // from settings rather than from three near-identical classes — the order in
        // assistant.providers is the fallback order.
        services.AddSingleton<ApiKeyStore>();
        services.AddSingleton(sp => new ConversationStore(
            sp.GetRequiredService<IConfigurationService>().Settings.Assistant.HistoryLimit,
            sp.GetRequiredService<ILogger<ConversationStore>>()));

        services.AddSingleton<IEnumerable<IAssistantProvider>>(sp =>
        {
            var assistant = sp.GetRequiredService<IConfigurationService>().Settings.Assistant;
            var keys = sp.GetRequiredService<ApiKeyStore>();
            var http = sp.GetRequiredService<HttpClient>();
            var loggerFactory = sp.GetRequiredService<ILoggerFactory>();
            var timeout = TimeSpan.FromSeconds(Math.Max(1, assistant.TimeoutSeconds));

            return assistant.Providers
                .Select(p => (IAssistantProvider)new OpenAiCompatibleProvider(
                    p,
                    keys,
                    http,
                    timeout,
                    loggerFactory.CreateLogger($"Assistant.{p.Name}")))
                .ToArray();
        });

        services.AddSingleton<IAnswerLinkValidator, AnswerLinkValidator>();
        services.AddSingleton<AssistantService>();
        services.AddSingleton<AssistantInputWindow>();
        services.AddSingleton<AssistantBubbleWindow>();
        services.AddSingleton<AssistantHistoryWindow>();
        services.AddSingleton<AssistantSetupWindow>();

        // Functions drawer
        services.AddSingleton<FunctionsDrawerWindow>();
    }
}
