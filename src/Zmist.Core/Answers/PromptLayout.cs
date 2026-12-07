using Zmist.Core.Claude;
using Zmist.Core.Costs;

namespace Zmist.Core.Answers;

/// <summary>
/// The Haiku requests of 1.0 spec §4.5: quick answer, page selection and the cache warm-up share
/// the system prefix byte for byte; the task goes last.
/// <code>
/// system   [1] instruction  [2] space  [3] maps  [4] reads in full  ── breakpoint 1
///          [5] conversation materials                               ── breakpoint 2
/// messages [6] summary  [7] last 5 min  [8] found pages  [9] screenshot  [10] task
/// </code>
/// </summary>
public static class HaikuPromptLayout
{
    public static IReadOnlyList<ContentBlock> SystemBlocks(AnswerContext context)
    {
        List<ContentBlock> shared = [new ContentBlock.Text(Prompts.SharedHaikuInstruction), new ContentBlock.Text(Prompts.SpaceText(context.Space)), .. context.PageMaps, .. context.ReadsInFull];
        var blocks = WithBreakpoint(shared);
        if (context.ConversationMaterials.Count > 0)
        {
            blocks.AddRange(WithBreakpoint([.. context.ConversationMaterials]));
        }
        return blocks;
    }

    public static ClaudeRequest Request(
        RequestPurpose purpose, AnswerContext context, ConversationWindow window, DateTimeOffset callStart, string task,
        IReadOnlyList<ContentBlock>? foundPages = null, EncodedImage? screenshot = null)
    {
        var content = new List<ContentBlock>();
        if (window.Summary.Length > 0)
        {
            content.Add(new ContentBlock.Text(Prompts.SummaryHeader(window.Summary)));
        }
        if (window.Utterances.Count > 0)
        {
            content.Add(new ContentBlock.Text(Prompts.TranscriptHeader(window.Transcript(callStart))));
        }
        content.AddRange(foundPages ?? []);
        if (screenshot is not null)
        {
            content.Add(screenshot.Block);
        }
        content.Add(new ContentBlock.Text(task));
        var maxTokens = purpose switch
        {
            RequestPurpose.QuickAnswer => Budgets.QuickAnswerMaxTokens,
            RequestPurpose.PageSelection => Budgets.PageSelectionMaxTokens,
            _ => 0,
        };
        return new ClaudeRequest(purpose, ClaudeModel.Haiku, maxTokens, SystemBlocks(context), [new ClaudeMessage(MessageRole.User, content)]);
    }

    /// <summary>The warm-up: the same prefix, nothing generated.</summary>
    public static ClaudeRequest WarmRequest(AnswerContext context) =>
        new(RequestPurpose.CacheWarm, ClaudeModel.Haiku, 0, SystemBlocks(context), [new ClaudeMessage(MessageRole.User, [new ContentBlock.Text("Ready.")])]);

    private static List<ContentBlock> WithBreakpoint(List<ContentBlock> blocks)
    {
        if (blocks.Count == 0 || blocks[^1] is not ContentBlock.Text last)
        {
            return blocks;
        }
        blocks[^1] = last with { Cache = CacheBreakpoint.OneHour };
        return blocks;
    }
}

/// <summary>The detailed request of 1.0 spec §4.5: no cache anywhere.</summary>
public static class DetailedPromptLayout
{
    public static ClaudeRequest Request(
        DetailedModel model, AnswerContext context, ConversationWindow window, DateTimeOffset callStart, string question,
        IReadOnlyList<ContentBlock>? pages = null, IReadOnlyList<EncodedImage>? pageImages = null, EncodedImage? screenshot = null,
        IReadOnlyList<ToolDefinition>? tools = null)
    {
        var content = new List<ContentBlock>();
        if (context.SectionMaps.Count > 0)
        {
            content.Add(new ContentBlock.Text(string.Join("\n", context.SectionMaps)));
        }
        if (window.Summary.Length > 0)
        {
            content.Add(new ContentBlock.Text(Prompts.SummaryHeader(window.Summary)));
        }
        if (window.Utterances.Count > 0)
        {
            content.Add(new ContentBlock.Text(Prompts.TranscriptHeader(window.Transcript(callStart))));
        }
        content.AddRange(pages ?? []);
        content.AddRange((pageImages ?? []).Select(image => image.Block));
        if (screenshot is not null)
        {
            content.Add(screenshot.Block);
        }
        content.Add(new ContentBlock.Text(Prompts.DetailedQuestion(question)));
        var claudeModel = model.ToClaudeModel();
        return new ClaudeRequest(
            RequestPurpose.DetailedAnswer, claudeModel, Budgets.DetailedAnswerMaxTokens(claudeModel),
            [new ContentBlock.Text(Prompts.DetailedInstruction), new ContentBlock.Text(Prompts.SpaceText(context.Space))],
            [new ClaudeMessage(MessageRole.User, content)])
        {
            Tools = tools ?? [],
        };
    }
}
