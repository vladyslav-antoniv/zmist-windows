using Zmist.Core.Costs;
using Zmist.Core.Text;

namespace Zmist.Core.Claude;

/// <summary>Checks a request against the cost guardrails before it leaves the computer.</summary>
public static class RequestGuard
{
    public static void Check(ClaudeRequest request)
    {
        var breakpoints = request.AllBlocks.Count(block => block.CacheMark is not null);
        if (breakpoints > 0 && !request.Model.AllowsCaching())
        {
            throw new ClaudeRequestRefusedException(new ClaudeRequestRefusal.CacheOnDetailedModel());
        }
        if (breakpoints > 4)
        {
            throw new ClaudeRequestRefusedException(new ClaudeRequestRefusal.TooManyBreakpoints(breakpoints));
        }
        if (request.Model == ClaudeModel.Haiku)
        {
            var estimate = EstimatedInputTokens(request);
            if (estimate > Budgets.HaikuMaxInputTokens)
            {
                throw new ClaudeRequestRefusedException(new ClaudeRequestRefusal.HaikuTooLarge(estimate));
            }
        }
    }

    /// <summary>Counted weights where known, a conservative estimate elsewhere.</summary>
    public static int EstimatedInputTokens(ClaudeRequest request)
    {
        var toolText = request.Tools.Sum(tool => Graphemes.Count(tool.Description) + Graphemes.Count(tool.InputSchemaJson));
        return request.AllBlocks.Aggregate(toolText / Budgets.ConservativeCharactersPerToken, (sum, block) => sum + TokensOf(block));
    }

    public static int TokensOf(ContentBlock block) => block switch
    {
        ContentBlock.Text text => Weighted(text.Value, text.Weight),
        ContentBlock.SearchResult result => Weighted(result.Body, result.Weight),
        ContentBlock.Image image => image.PixelWidth * image.PixelHeight / Budgets.ImagePixelsPerToken,
        ContentBlock.ToolUse use => Graphemes.Count(use.InputJson) / Budgets.ConservativeCharactersPerToken,
        ContentBlock.ToolResult result => result.Content.Sum(TokensOf),
        ContentBlock.Thinking thinking => (Graphemes.Count(thinking.Value) + Graphemes.Count(thinking.Signature)) / Budgets.ConservativeCharactersPerToken,
        _ => throw new ArgumentOutOfRangeException(nameof(block)),
    };

    private static int Weighted(string text, TokenWeight weight) =>
        weight is TokenWeight.Counted counted ? counted.Tokens : Graphemes.Count(text) / Budgets.ConservativeCharactersPerToken;
}
