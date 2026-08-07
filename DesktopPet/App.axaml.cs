using System;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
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
            desktop.MainWindow = _serviceProvider.GetRequiredService<MainWindow>();

            // A second, independent always-on-top window for the "now playing" bubble — shown
            // and hidden on its own schedule, never the app's main window.
            _serviceProvider.GetRequiredService<MusicBubbleWindow>().Show();
        }

        base.OnFrameworkInitializationCompleted();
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

        // State machine
        services.AddSingleton<IPetState, IdleState>();
        services.AddSingleton<IPetState, IdleAltState>();
        services.AddSingleton<IPetState, WalkingState>();
        services.AddSingleton<IPetState, CorneredState>();
        services.AddSingleton<IPetState, JumpingState>();
        services.AddSingleton<IPetState, DivingState>();
        services.AddSingleton<IPetState, EmergingState>();
        services.AddSingleton<IPetState, SleepingState>();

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

        services.AddSingleton<MainWindow>();

        // Now-playing bubble
        services.AddSingleton<IMediaInfoService, SystemMediaWatcher>();
        services.AddSingleton<MusicBubbleWindow>();
    }
}
