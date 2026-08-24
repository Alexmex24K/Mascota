using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Core.Assistant;

/// <summary>
/// The conversation as it survives restarts: one JSON file beside the executable holding every
/// exchange, oldest first. It backs two different needs at once — the recent slice replayed to
/// the model so it remembers what was just said, and the full log the history window shows.
///
/// Deliberately plain and local. Nothing here leaves the machine except the slice the assistant
/// service chooses to send, and deleting the file is a complete reset.
/// </summary>
public sealed class ConversationStore
{
    private const string FileName = "conversation.json";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
    };

    private readonly string _path;
    private readonly int _historyLimit;
    private readonly ILogger<ConversationStore> _logger;
    private readonly List<ChatTurn> _turns = new();
    private readonly object _gate = new();

    public ConversationStore(int historyLimit, ILogger<ConversationStore> logger)
    {
        _historyLimit = Math.Max(2, historyLimit);
        _logger = logger;
        _path = Path.Combine(AppContext.BaseDirectory, FileName);
        Load();
    }

    /// <summary>Everything on record, oldest first.</summary>
    public IReadOnlyList<ChatTurn> All
    {
        get
        {
            lock (_gate)
            {
                return _turns.ToArray();
            }
        }
    }

    /// <summary>
    /// The tail of the conversation to replay as context, trimmed to both limits at once: at most
    /// <paramref name="maxTurns"/> messages, and at most <paramref name="charBudget"/> characters
    /// total. The character cap is what actually protects the request — turn count says nothing
    /// about size, and one pasted stack trace can outweigh a dozen short exchanges.
    ///
    /// Trimming walks backwards from the newest so the model always keeps what was said most
    /// recently, and never starts on an assistant reply whose question got cut.
    /// </summary>
    public IReadOnlyList<ChatTurn> RecentContext(int maxTurns, int charBudget)
    {
        lock (_gate)
        {
            var picked = new List<ChatTurn>();
            var used = 0;

            for (var i = _turns.Count - 1; i >= 0 && picked.Count < maxTurns; i--)
            {
                var turn = _turns[i];
                if (used + turn.Content.Length > charBudget && picked.Count > 0)
                {
                    break;
                }

                picked.Add(turn);
                used += turn.Content.Length;
            }

            picked.Reverse();

            if (picked.Count > 0 && picked[0].Role == ChatTurn.Assistant)
            {
                picked.RemoveAt(0);
            }

            return picked;
        }
    }

    public void Append(ChatTurn turn)
    {
        lock (_gate)
        {
            _turns.Add(turn);

            if (_turns.Count > _historyLimit)
            {
                _turns.RemoveRange(0, _turns.Count - _historyLimit);
            }

            Save();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _turns.Clear();
            Save();
            _logger.LogInformation("Conversation history cleared");
        }
    }

    private void Load()
    {
        if (!File.Exists(_path))
        {
            return;
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<List<ChatTurn>>(File.ReadAllText(_path));
            if (loaded is not null)
            {
                _turns.AddRange(loaded);
                _logger.LogInformation("Loaded {Count} remembered messages", _turns.Count);
            }
        }
        catch (Exception ex)
        {
            // A corrupt file must not stop the pet from starting; losing the transcript is a far
            // smaller problem than refusing to launch over it.
            _logger.LogWarning(ex, "Could not read the conversation file; starting fresh");
        }
    }

    private void Save()
    {
        try
        {
            File.WriteAllText(_path, JsonSerializer.Serialize(_turns, SerializerOptions));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not save the conversation");
        }
    }
}
