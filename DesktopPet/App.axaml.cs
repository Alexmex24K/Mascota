using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DesktopPet.Core.Assistant;
using System.Net.Http;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using DesktopPet.Core.Actions;
using DesktopPet.Core.Animation;
using DesktopPet.Core.Audio;
using DesktopPet.Core.Behaviour;
using DesktopPet.Core.Configuration;
using DesktopPet.Core.Input;
using DesktopPet.Core.Media;
using DesktopPet.Core.Particles;
using DesktopPet.Core.Physics;
using DesktopPet.Core.Rendering;
using DesktopPet.Core.StateMachine;
using DesktopPet.Core.StateMachine.States;
using DesktopPet.Core.Voice;
using DesktopPet.Helpers;
using DesktopPet.Services;
using DesktopPet.Services.Voice;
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
        _serviceProvider.GetRequiredService<AssistantPrefsStore>().ApplyTo(config.Settings.Assistant);
        var displayPrefs = _serviceProvider.GetRequiredService<DisplayPrefsStore>();
        _serviceProvider.GetRequiredService<AvaloniaScreenBoundsProvider>().AssignedScreenIndex = displayPrefs.AssignedScreenIndex;
        var appPrefs = _serviceProvider.GetRequiredService<AppPrefsStore>();
        if (config.Settings.DebugMode)
        {
            _levelSwitch.MinimumLevel = Serilog.Events.LogEventLevel.Debug;
        }

        // Force creation now so any load-time exceptions surface before the window opens.
        var atlas = _serviceProvider.GetRequiredService<SpriteAtlas>();
        var savedPalette = PetThemePalette.FindById(appPrefs.Current.PaletteId);
        PixelArtFrame.ApplyPalette(savedPalette);
        atlas.ApplyPalette(savedPalette);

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
            SetupMusicVibe();
            desktop.Exit += (_, _) =>
            {
                _serviceProvider?.GetService<Win32GlobalHotkeyService>()?.Dispose();
                _serviceProvider?.GetService<VoiceOrchestratorService>()?.Dispose();
                _serviceProvider?.GetService<ReminderPomodoroService>()?.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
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

            // Keep the drawer (and therefore the prompt box) open while the user is typing —
            // clicking inside the text box or button must never dismiss it; only House, History,
            // Escape, submitting, or explicitly toggling the drawer shuts it.
            drawer.ShouldStayOpen = () => input.IsOpen;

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
            input.ThinkingStarted += bubble.ShowThinking;
            input.StreamUpdated += bubble.ShowStreaming;
            input.ThinkingCancelled += bubble.DismissThinking;
            input.Answered += bubble.Show;
            bubble.FollowUpRequested += () =>
            {
                if (assistant.IsUsable)
                {
                    input.Open();
                }
                else
                {
                    setup.ShowSetup();
                }
            };

            // Theme skin switching (live repaint of sprite atlas + all pixel-art UI frames & icons)
            var atlas = _serviceProvider!.GetRequiredService<SpriteAtlas>();
            var petContext = _serviceProvider!.GetRequiredService<PetContext>();
            var mediaWatcher = _serviceProvider!.GetRequiredService<IMediaInfoService>();
            var appPrefs = _serviceProvider!.GetRequiredService<AppPrefsStore>();
            var mainWindow = _serviceProvider!.GetRequiredService<MainWindow>();
            _serviceProvider!.GetRequiredService<WindowsDesktopActionExecutor>().TopLevelProvider = () => mainWindow;

            setup.PaletteSelected += palette =>
            {
                PixelArtFrame.ApplyPalette(palette);
                atlas.ApplyPalette(palette);
            };
            setup.MusicVibeToggled += enabled =>
            {
                petContext.IsMusicVibing = enabled && mediaWatcher.IsPlaying;
            };
            setup.HotkeyChanged += input.RefreshStatusHint;

            // Global hotkey to summon the assistant prompt from any desktop app
            var hotkeys = _serviceProvider!.GetRequiredService<Win32GlobalHotkeyService>();
            hotkeys.Pressed += () => Dispatcher.UIThread.Post(() =>
            {
                if (history.IsVisible)
                {
                    history.Hide();
                }

                if (assistant.IsUsable)
                {
                    input.Toggle();
                }
                else
                {
                    setup.ShowSetup();
                }
            });
            hotkeys.Start(appPrefs.Current.GlobalHotkey);

            // Push-to-Talk voice pipeline (global WH_KEYBOARD_LL hook + WinMM recorder + STT)
            var voice = _serviceProvider!.GetRequiredService<VoiceOrchestratorService>();
            voice.ListeningStarted += () => Dispatcher.UIThread.Post(() =>
            {
                var pttKey = string.IsNullOrWhiteSpace(appPrefs.Current.PushToTalkHotkey) ? "Mic" : appPrefs.Current.PushToTalkHotkey;
                var hint = appPrefs.Current.PushToTalkToggleMode
                    ? $"pulsa {pttKey} para enviar · Esc"
                    : $"suelta {pttKey} · Esc";
                input.SetMicButtonListening(true);
                bubble.ShowListening(hint);
            });
            voice.AudioLevelUpdated += (rms, sec) => Dispatcher.UIThread.Post(() =>
            {
                bubble.UpdateListeningLevel(rms, sec);
            });
            voice.TranscribingStarted += () => Dispatcher.UIThread.Post(() =>
            {
                input.SetMicButtonListening(false);
                bubble.ShowStreaming("Transcribiendo tu voz…", "voz");
            });
            voice.TranscriptReady += (transcript, engineUsed) => Dispatcher.UIThread.Post(() =>
            {
                input.SetMicButtonListening(false);
                if (appPrefs.Current.VoiceAutoSend)
                {
                    _ = input.SubmitVoicePromptAsync(transcript, engineUsed);
                }
                else
                {
                    bubble.DismissThinking();
                    input.SetDraftFromVoice(transcript);
                }
            });
            voice.VoiceFailed += err => Dispatcher.UIThread.Post(() =>
            {
                input.SetMicButtonListening(false);
                bubble.Show(new AssistantAnswer(false, err, "voz"));
            });
            voice.VoiceCancelled += () => Dispatcher.UIThread.Post(() =>
            {
                input.SetMicButtonListening(false);
                bubble.DismissListening();
                bubble.DismissThinking();
            });
            voice.StartHook();

            // Pomodoro & natural-language reminders with celebratory jump + water bubbles
            var reminders = _serviceProvider!.GetRequiredService<ReminderPomodoroService>();
            drawer.PomodoroMessage += msg => bubble.Show(new AssistantAnswer(true, msg, "pomodoro", LinkWasVerified: true));
            reminders.AlertFired += (msg, _) => Dispatcher.UIThread.Post(() =>
            {
                if (!mainWindow.IsInHouse && petContext.Body.IsGrounded)
                {
                    petContext.Particles.EmitSplashBurst(0, -14, 10);
                    for (var i = 0; i < 6; i++)
                    {
                        petContext.Particles.EmitBubble((i - 2.5) * 6, -20);
                    }
                    _serviceProvider!.GetRequiredService<PetStateMachine>().ForceTransition(
                        PetStateId.Jumping,
                        new StateParameters { Direction = petContext.Body.FacingDirection });
                }

                bubble.Show(new AssistantAnswer(true, msg, "pomodoro", LinkWasVerified: true));
            });

            // Warm up TLS/HTTP2 to the active AI provider silently in the background.
            _ = assistant.WarmUpAsync(CancellationToken.None);

            drawer.HistoryRequested += () =>
            {
                input.Collapse();
                if (setup.IsVisible)
                {
                    setup.Hide();
                }

                history.ShowHistory();
            };

            drawer.SettingsRequested += () =>
            {
                input.Collapse();
                if (history.IsVisible)
                {
                    history.Hide();
                }

                setup.ShowSetup();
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

    private void SetupMusicVibe()
    {
        var media = _serviceProvider!.GetRequiredService<IMediaInfoService>();
        var petContext = _serviceProvider!.GetRequiredService<PetContext>();
        var appPrefs = _serviceProvider!.GetRequiredService<AppPrefsStore>();

        petContext.IsMusicVibing = appPrefs.Current.MusicVibeEnabled && media.IsPlaying;
        media.PlaybackStateChanged += isPlaying =>
            Dispatcher.UIThread.Post(() => petContext.IsMusicVibing = appPrefs.Current.MusicVibeEnabled && isPlaying);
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
        services.AddSingleton<DisplayPrefsStore>();
        services.AddSingleton<AppPrefsStore>();
        services.AddSingleton<Win32GlobalHotkeyService>();
        services.AddSingleton<ReminderPomodoroService>();
        services.AddSingleton<IWindowsStartupService, WindowsStartupService>();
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
        services.AddSingleton<AssistantPrefsStore>();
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
        services.AddSingleton<IScreenCaptureService, Win32ScreenCaptureService>();
        services.AddSingleton<WindowsAudioControl>();
        services.AddSingleton<WindowsMediaControl>();
        services.AddSingleton<WindowsWindowManager>();
        services.AddSingleton<WebResearchService>();
        services.AddSingleton<CloudAndFileService>();
        services.AddSingleton<WindowsDesktopActionExecutor>();
        services.AddSingleton<IDesktopActionExecutor>(sp => sp.GetRequiredService<WindowsDesktopActionExecutor>());
        services.AddSingleton<WinMmAudioRecorder>();
        services.AddSingleton<Win32PushToTalkHookService>();
        services.AddSingleton<ISpeechToTextProvider, GeminiAudioTranscriber>();
        services.AddSingleton<ISpeechToTextProvider, GroqWhisperTranscriber>();
        services.AddSingleton<ISpeechToTextProvider, WindowsSpeechTranscriber>();
        services.AddSingleton<VoiceOrchestratorService>();
        services.AddSingleton<ActionConfirmWindow>();
        services.AddSingleton<AssistantService>();
        services.AddSingleton<AssistantInputWindow>();
        services.AddSingleton<AssistantBubbleWindow>();
        services.AddSingleton<AssistantHistoryWindow>();
        services.AddSingleton<AssistantSetupWindow>();

        // Functions drawer
        services.AddSingleton<FunctionsDrawerWindow>();
    }
}
