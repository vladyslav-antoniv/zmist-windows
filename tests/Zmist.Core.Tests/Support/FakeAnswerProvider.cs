using System.Runtime.CompilerServices;
using Zmist.Core.Claude;

namespace Zmist.Core.Tests.Support;

/// <summary>Answers each request from a script and remembers every request.</summary>
public sealed class FakeAnswerProvider(IEnumerable<FakeAnswerProvider.Script> scripts) : IAnswerProvider
{
    public abstract record Script
    {
        public sealed record Answer(string Text, TokenUsage Usage) : Script;

        public sealed record Failure(ClaudeError Error) : Script;

        /// <summary>Streams the text, then waits until cancelled.</summary>
        public sealed record Hang(string Text) : Script;

        /// <summary>Asks for a tool.</summary>
        public sealed record Tool(string Name, string Input, TokenUsage Usage) : Script;

        /// <summary>Answers with a citation of a page.</summary>
        public sealed record Cited(string Text, string Source, TokenUsage Usage) : Script;

        /// <summary>Streams the text and ends with this <c>stop_reason</c>.</summary>
        public sealed record Ended(string Text, string StopReason, TokenUsage Usage) : Script;

        /// <summary>Answers once the test advances the gate by a second; a stop meanwhile does not hurry it.</summary>
        public sealed record Gated(ManualTimeSource Gate, string Text, TokenUsage Usage) : Script;
    }

    private readonly Lock _lock = new();
    private readonly Queue<Script> _scripts = new(scripts);
    private readonly List<ClaudeRequest> _received = [];

    public IReadOnlyList<ClaudeRequest> Requests
    {
        get
        {
            lock (_lock)
            {
                return [.. _received];
            }
        }
    }

    public async IAsyncEnumerable<AnswerEvent> StreamAnswerAsync(ClaudeRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Script script;
        lock (_lock)
        {
            _received.Add(request);
            script = _scripts.Count == 0 ? new Script.Failure(new ClaudeError.Overloaded()) : _scripts.Dequeue();
        }
        await Task.Yield();
        switch (script)
        {
            case Script.Answer answer:
                yield return new AnswerEvent.Text(answer.Text);
                yield return new AnswerEvent.Finished("end_turn", answer.Usage, [new ContentBlock.Text(answer.Text)]);
                break;
            case Script.Failure failure:
                throw new ClaudeException(failure.Error);
            case Script.Tool tool:
                yield return new AnswerEvent.Finished("tool_use", tool.Usage, [new ContentBlock.ToolUse("tu", tool.Name, tool.Input)]);
                break;
            case Script.Cited cited:
                yield return new AnswerEvent.Cited(new Citation(cited.Source, "t", "c"));
                yield return new AnswerEvent.Text(cited.Text);
                yield return new AnswerEvent.Finished("end_turn", cited.Usage, [new ContentBlock.Text(cited.Text)]);
                break;
            case Script.Ended ended:
                if (ended.Text.Length > 0)
                {
                    yield return new AnswerEvent.Text(ended.Text);
                }
                yield return new AnswerEvent.Finished(ended.StopReason, ended.Usage, [new ContentBlock.Text(ended.Text)]);
                break;
            case Script.Gated gated:
                await gated.Gate.SleepAsync(TimeSpan.FromSeconds(1), CancellationToken.None);
                yield return new AnswerEvent.Text(gated.Text);
                yield return new AnswerEvent.Finished("end_turn", gated.Usage, [new ContentBlock.Text(gated.Text)]);
                break;
            case Script.Hang hang:
                yield return new AnswerEvent.Text(hang.Text);
                await Task.Delay(Timeout.Infinite, cancellationToken);
                break;
        }
    }
}
