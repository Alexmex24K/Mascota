using DesktopPet.Core.Behaviour;
using DesktopPet.Services;
using DesktopPet.UI;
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

    [Fact]
    public void BeginAssistant_ThinkingFollowedByAnswer_KeepsSingleBalancedPause()
    {
        var behaviour = new CountingBehaviour();
        var coordinator = new BubbleCoordinator(behaviour);

        // First claim for the compact thinking indicator
        coordinator.BeginAssistant();
        Assert.Equal(1, behaviour.PauseCalls);
        Assert.Equal(1, behaviour.NetPauses);

        // Second claim when the answer replaces the thinking indicator in the same window
        coordinator.BeginAssistant();
        Assert.Equal(1, behaviour.PauseCalls);
        Assert.Equal(1, behaviour.NetPauses);
        Assert.False(coordinator.TryBeginMusic());

        // Single release when the answer finishes retracting
        coordinator.EndAssistant();
        Assert.Equal(1, behaviour.ResumeCalls);
        Assert.Equal(0, behaviour.NetPauses);
    }

    [Fact]
    public void ComputeThinkingDotLift_FollowsStaggeredWaveAndPause()
    {
        // Peak of dot 0 at 0.21s, dot 1 at 0.39s, dot 2 at 0.57s (cycle = 1.05s)
        Assert.Equal(3, AssistantBubbleCanvas.ComputeThinkingDotLift(0.21, 0));
        Assert.Equal(0, AssistantBubbleCanvas.ComputeThinkingDotLift(0.21, 2));

        Assert.Equal(3, AssistantBubbleCanvas.ComputeThinkingDotLift(0.39, 1));

        Assert.Equal(0, AssistantBubbleCanvas.ComputeThinkingDotLift(0.57, 0));
        Assert.Equal(3, AssistantBubbleCanvas.ComputeThinkingDotLift(0.57, 2));

        // Brief pause window at the end of the cycle: all dots at rest (0)
        Assert.Equal(0, AssistantBubbleCanvas.ComputeThinkingDotLift(0.90, 0));
        Assert.Equal(0, AssistantBubbleCanvas.ComputeThinkingDotLift(0.90, 1));
        Assert.Equal(0, AssistantBubbleCanvas.ComputeThinkingDotLift(0.90, 2));

        // Cyclic wrap matches first cycle
        Assert.Equal(
            AssistantBubbleCanvas.ComputeThinkingDotLift(0.39, 1),
            AssistantBubbleCanvas.ComputeThinkingDotLift(0.39 + AssistantBubbleCanvas.ThinkingCycleSeconds, 1));

        // Out-of-range index returns 0 safely
        Assert.Equal(0, AssistantBubbleCanvas.ComputeThinkingDotLift(0.21, -1));
        Assert.Equal(0, AssistantBubbleCanvas.ComputeThinkingDotLift(0.21, 3));
    }
}
