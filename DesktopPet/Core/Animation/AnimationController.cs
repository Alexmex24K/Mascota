using System;
using Avalonia;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Core.Animation;

/// <inheritdoc cref="IAnimationController"/>
public sealed class AnimationController : IAnimationController
{
    private readonly SpriteAtlas _atlas;
    private readonly ILogger<AnimationController> _logger;

    private AnimationClip? _current;
    private int _frameIndex;
    private double _elapsed;
    private bool _finished;
    private bool _completionRaised;

    private string? _queuedClip;

    public string? CurrentClipName => _current?.Name;
    public Rect CurrentFrameRect => _current is null ? default : _current.FrameRects[_frameIndex];
    public double CurrentRenderScale => _current?.RenderScale ?? 1.0;
    public double CurrentBottomPadding => _current?.BottomPadding ?? 0;
    public bool IsPlaying => _current is not null && !_finished;

    public double CurrentProgress =>
        _current is null || _current.FrameRects.Count <= 1
            ? 0
            : Math.Clamp(_frameIndex / (double)(_current.FrameRects.Count - 1), 0, 1);

    public event Action<string>? AnimationCompleted;

    public AnimationController(SpriteAtlas atlas, ILogger<AnimationController> logger)
    {
        _atlas = atlas;
        _logger = logger;
    }

    public void Play(string clipName, bool forceRestart = false)
    {
        var clip = _atlas.GetClip(clipName);

        if (!forceRestart && _current is not null && _current.Name.Equals(clipName, StringComparison.OrdinalIgnoreCase) && !_finished)
        {
            return;
        }

        var canPreempt = _current is null || _finished || clip.Priority >= _current.Priority;
        if (!canPreempt)
        {
            _queuedClip = clipName;
            return;
        }

        StartClip(clip);
    }

    public void PlayAuthoritative(string clipName)
    {
        var clip = _atlas.GetClip(clipName);
        _queuedClip = null;

        if (_current is not null && _current.Name.Equals(clipName, StringComparison.OrdinalIgnoreCase) && !_finished)
        {
            return;
        }

        StartClip(clip);
    }

    private void StartClip(AnimationClip clip)
    {
        _current = clip;
        _frameIndex = 0;
        _elapsed = 0;
        _finished = false;
        _completionRaised = false;

        _logger.LogDebug("Animation started: {Clip}", clip.Name);
    }

    public void PlayAuthoritativeAt(string clipName, double progress)
    {
        var clip = _atlas.GetClip(clipName);
        _queuedClip = null;

        var lastIndex = Math.Max(0, clip.FrameRects.Count - 1);
        _current = clip;
        _frameIndex = (int)Math.Round(Math.Clamp(progress, 0, 1) * lastIndex);

        // Seed the clock at the frame's own start so the rest of the clip plays out at its normal
        // rate from here, rather than immediately stepping again.
        _elapsed = _frameIndex * clip.FrameDurationSeconds;
        _finished = !clip.Loop && _frameIndex >= lastIndex;
        _completionRaised = _finished;

        _logger.LogDebug("Animation entered mid-way: {Clip} at frame {Frame}/{Last}", clip.Name, _frameIndex, lastIndex);
    }

    public void PlayAuthoritativeAtEnd(string clipName)
    {
        var clip = _atlas.GetClip(clipName);
        _queuedClip = null;

        _current = clip;
        _frameIndex = Math.Max(0, clip.FrameRects.Count - 1);
        _elapsed = clip.FrameDurationSeconds * clip.FrameRects.Count;
        _finished = true;
        // Already "done" by construction — not a real completion event, so don't raise it.
        _completionRaised = true;

        _logger.LogDebug("Animation jumped to end: {Clip}", clip.Name);
    }

    public void Update(double deltaSeconds)
    {
        if (_current is null)
        {
            return;
        }

        if (_finished)
        {
            TryDequeue();
            return;
        }

        _elapsed += deltaSeconds;
        var frameDuration = _current.FrameDurationSeconds;
        var rawIndex = (int)(_elapsed / frameDuration);

        if (rawIndex < _current.FrameRects.Count)
        {
            _frameIndex = rawIndex;
            return;
        }

        if (_current.Loop)
        {
            _frameIndex = rawIndex % _current.FrameRects.Count;
            return;
        }

        _frameIndex = _current.FrameRects.Count - 1;
        _finished = true;

        if (!_completionRaised)
        {
            _completionRaised = true;
            AnimationCompleted?.Invoke(_current.Name);
        }

        TryDequeue();
    }

    private void TryDequeue()
    {
        if (_queuedClip is null)
        {
            return;
        }

        var name = _queuedClip;
        _queuedClip = null;
        Play(name);
    }
}
