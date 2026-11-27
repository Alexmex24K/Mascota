using DesktopPet.Core.Behaviour;
using DesktopPet.Services;
using Xunit;

namespace DesktopPet.Tests;

public sealed class BubbleCoordinatorTests
{
    private sealed class CountingBehaviour : IBehaviourEngine
    {
        public bool IsHidePeeking => false;
        public int PauseCalls { get; private set; }
        public int ResumeCalls { get; private set; }
        public int NetPauses => PauseCalls - ResumeCalls;

        public void Update(double deltaSeconds) { }
        public void NotifyClicked() { }
        public void PauseForBubble() => PauseCalls++;
        public void ResumeFromBubble() => ResumeCalls++;
    }

    [Fact]
    public void BeginAssistant_WhileMusicActive_RequestsMusicDismissAndKeepsPetPausedUntilBothEnd()
    {
        var behaviour = new CountingBehaviour();
        var coordinator = new BubbleCoordinator(behaviour);
        var dismissCount = 0;
        coordinator.DismissMusicRequested += () => dismissCount++;

        Assert.True(coordinator.TryBeginMusic());
        Assert.Equal(1, behaviour.NetPauses);

        coordinator.BeginAssistant();
        Assert.Equal(1, dismissCount);
        Assert.Equal(2, behaviour.NetPauses);

        // Music finishes retracting while assistant is still up: pet must remain paused.
        coordinator.EndMusic();
        Assert.Equal(1, behaviour.NetPauses);

        // Assistant closes: now the pet can resume.
        coordinator.EndAssistant();
        Assert.Equal(0, behaviour.NetPauses);
    }

    [Fact]
    public void TryBeginMusic_WhileAssistantActive_ReturnsFalseAndDoesNotPause()
    {
        var behaviour = new CountingBehaviour();
        var coordinator = new BubbleCoordinator(behaviour);

        coordinator.BeginAssistant();
        Assert.False(coordinator.TryBeginMusic());
        Assert.Equal(1, behaviour.NetPauses);

        coordinator.EndAssistant();
        Assert.Equal(0, behaviour.NetPauses);
        Assert.True(coordinator.TryBeginMusic());
        Assert.Equal(1, behaviour.NetPauses);
    }

    [Fact]
    public void RepeatedMusicTracks_DoNotDoubleCountPause()
    {
        var behaviour = new CountingBehaviour();
        var coordinator = new BubbleCoordinator(behaviour);

        Assert.True(coordinator.TryBeginMusic());
        Assert.True(coordinator.TryBeginMusic());
        Assert.Equal(1, behaviour.NetPauses);

        coordinator.EndMusic();
        Assert.Equal(0, behaviour.NetPauses);
    }
}
