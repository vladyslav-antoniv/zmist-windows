using Zmist.Core.Claude;

namespace Zmist.Core.Costs;

/// <summary>
/// Every budget, length, size and timing Zmist works with. Each value names the
/// 1.0 spec section it comes from. No such number appears anywhere else.
/// </summary>
public static class Budgets
{
    // Haiku context (§3.5 «File modes», §4.5 «Requests»)

    /// <summary>All «reads in full» files together.</summary>
    public const int ReadsInFullTokens = 70_000;
    /// <summary>A Haiku request is refused above this, cache reads included.</summary>
    public const int HaikuMaxInputTokens = Pricing.HaikuLongPromptThreshold;
    /// <summary>Both Haiku cache breakpoints live this long.</summary>
    public static readonly TimeSpan HaikuCacheTtl = TimeSpan.FromSeconds(3_600);

    // Answers (§4.1–§4.3, §4.6)

    /// <summary>
    /// Room for both parts of an answer (<c>SpokenPart</c>). A ceiling, not a target: the prompt
    /// asks for about 55 words, and a Ukrainian word takes several tokens.
    /// </summary>
    public const int QuickAnswerMaxTokens = 400;
    public const int PageSelectionMaxTokens = 30;

    /// <summary>Opus cannot turn thinking off, and its thinking counts against <c>max_tokens</c>.</summary>
    public static int DetailedAnswerMaxTokens(ClaudeModel model) => model == ClaudeModel.Opus ? 3_000 : 1_000;

    /// <summary>A line shorter than this is a reaction, not something to answer.</summary>
    public const int QuestionMinimumWords = 3;
    /// <summary>Lines of the conversation the files are searched for.</summary>
    public const int RetrievalLines = 4;
    /// <summary>How far back from a reaction the line to answer is looked for.</summary>
    public static readonly TimeSpan QuestionLookBack = TimeSpan.FromSeconds(60);
    /// <summary>Utterances sent verbatim with a quick answer.</summary>
    public static readonly TimeSpan QuickConversationWindow = TimeSpan.FromSeconds(5 * 60);
    /// <summary>Utterances sent verbatim with a detailed answer.</summary>
    public static readonly TimeSpan DetailedConversationWindow = TimeSpan.FromSeconds(10 * 60);
    public static readonly TimeSpan RollingSummaryInterval = TimeSpan.FromSeconds(10 * 60);
    /// <summary>How often the recording asks whether the summary is due.</summary>
    public static readonly TimeSpan SummaryCheckInterval = TimeSpan.FromSeconds(60);
    /// <summary>Pages local search adds to a quick answer when some files are «searched».</summary>
    public const int QuickSearchPages = 4;
    /// <summary>Snippets that travel with page selection when some files are «searched».</summary>
    public const int SelectionSearchSnippets = 30;
    /// <summary>Characters of each snippet shown to page selection.</summary>
    public const int SnippetCharacters = 200;
    public const int SelectionMaxPages = 8;
    /// <summary>The safety net: local search adds its own best pages to a detailed answer.</summary>
    public const int SafetyNetSearchPages = 3;
    /// <summary>Ceiling for original pages in one detailed request.</summary>
    public const int DetailedPagesTokenCeiling = 10_000;
    /// <summary>"Wider": the same question again, with up to this many pages.</summary>
    public const int WiderMaxPages = 20;
    /// <summary>Neighbor pages that may join the selection when text stops midway.</summary>
    public const int NeighborPagesAllowance = 4;
    /// <summary>The detailed model may call a tool this many times.</summary>
    public const int DetailedToolRounds = 1;
    /// <summary>The rolling summary's length. Not in the spec: about 600 words.</summary>
    public const int RollingSummaryMaxTokens = 800;
    /// <summary>Screen 13's summary: a few bullet points.</summary>
    public const int AfterCallSummaryMaxTokens = 400;
    /// <summary>The newest part of a call the summary reads verbatim; older parts come from the rolling summary.</summary>
    public const int AfterCallTranscriptMaxCharacters = 60_000;
    /// <summary>Haiku caches nothing shorter than this; warming a smaller prefix would only pay for an uncached request.</summary>
    public const int HaikuMinimumCacheableTokens = 512;
    /// <summary>A failed answer request is repeated automatically this many times.</summary>
    public const int AutomaticRetries = 1;
    public static readonly TimeSpan AutomaticRetryDelay = TimeSpan.FromSeconds(1);

    // Files (§1.3 «Spaces», §3.3 «Pipeline», §3.4, §3.6–§3.8)

    public const int SpaceMaxFiles = 50;
    public const int FileMaxBytes = 100 * 1_024 * 1_024;
    public const int SpaceTextMaxCharacters = 4_000;
    public const int OtherSideNameMaxCharacters = 40;
    /// <summary>A page of text that has no pages of its own.</summary>
    public const int TextPartTokens = 600;
    public const int ChunkTokens = 400;
    /// <summary>The map is written from parts of at most this many tokens.</summary>
    public const int MapPartMaxTokens = 90_000;
    public const int DescriptionParallelRequests = 8;
    /// <summary>A description is 2–5 sentences; a scan transcription is a whole page.</summary>
    public const int DescriptionMaxTokens = 1_500;

    /// <summary>A map line is ~20 tokens (§3.6); room for sections and the file line.</summary>
    public static int MapMaxTokens(int pages) => 300 + pages * 40;

    /// <summary>Estimate of one description before it is paid: a 1,280 px page image is about 1,600 input tokens.</summary>
    public const int DescriptionEstimateInputTokens = 1_600;
    public const int DescriptionEstimateOutputTokens = 200;
    /// <summary>Pages per <c>count_tokens</c> request when weighing a file.</summary>
    public const int PagesPerCountRequest = 200;
    /// <summary>Chunks per embedder call.</summary>
    public const int EmbeddingBatch = 32;
    /// <summary>Preparation above this asks the user first.</summary>
    public static readonly Money PreparationConfirmAbove = Money.FromDollars(0.10);
    /// <summary>Under this many characters a page counts as visual.</summary>
    public const int VisualPageMinTextCharacters = 200;
    /// <summary>The box around the non-text shapes left after decoration must cover more than this share of the page.</summary>
    public const double VisualPageShapeBoxShare = 0.03;
    /// <summary>A shape no thicker than this is a rule: a divider, a header or footer line.</summary>
    public const double VisualPageRuleMaxThicknessPoints = 3.0;
    /// <summary>A frame whose box covers this share of the page's width and height is a page border.</summary>
    public const double VisualPageBorderCoverage = 0.85;
    /// <summary>Small marks inside this outer band of the page are decoration: a logo, a stamp.</summary>
    public const double VisualPageMarginShare = 0.1;
    /// <summary>"Small" for a margin mark: its box is under this share of the page.</summary>
    public const double VisualPageSmallShapeShare = 0.01;
    /// <summary>Fewer dark pixels than this is a speck left around masked text.</summary>
    public const int VisualPageSpeckPixels = 6;
    /// <summary>Long side of a rendered page image and of a screenshot for the quick model.</summary>
    public const int ImageLongSidePixels = 1_280;
    /// <summary>Only for cutting text into ~600-token parts before it is counted; never for weights or prices.</summary>
    public const int SplitCharactersPerToken = 3;
    public const double JpegQuality = 0.8;
    /// <summary>Long side of the render used to find "ink outside the text".</summary>
    public const int InkProbeLongSidePixels = 800;
    public const int TableRowsPerPage = 200;
    public const int TableMaxRows = 2_000;

    // Token estimates

    /// <summary>One token per character over-counts both English and Ukrainian, so an estimate under the Haiku ceiling is under it for real.</summary>
    public const int ConservativeCharactersPerToken = 1;
    /// <summary>Anthropic's image token formula: width × height / 750.</summary>
    public const int ImagePixelsPerToken = 750;

    // Transcription (§2.3 «Soniox», §2.4 «Utterances»)

    public const int AudioSampleRate = 16_000;
    /// <summary>Echo cancellation on the microphone. Off, as on the Mac (Windows 1.0 spec §2.1).</summary>
    public const bool MicrophoneVoiceProcessing = false;
    /// <summary>On loudspeakers the microphone is muted while the other side sounds and this long after.</summary>
    public static readonly TimeSpan LoudspeakerEchoTail = TimeSpan.FromMilliseconds(250);
    /// <summary>After a device change a source that could not start is tried once more this much later, then reported.</summary>
    public static readonly TimeSpan MicrophoneRestartRetryDelay = TimeSpan.FromSeconds(1);
    /// <summary>A source that has delivered no audio this long after the start is reported.</summary>
    public static readonly TimeSpan AudioArrivalDeadline = TimeSpan.FromSeconds(10);
    /// <summary>How often the debug log gets a line about each channel.</summary>
    public static readonly TimeSpan DebugMeterInterval = TimeSpan.FromSeconds(5);
    /// <summary>At launch a debug log larger than this keeps only its newest <see cref="DebugLogKeptBytes"/>.</summary>
    public const int DebugLogMaxBytes = 5 * 1_048_576;
    public const int DebugLogKeptBytes = 1_048_576;
    /// <summary>Empty conversions in a row before the debug log reports a fault.</summary>
    public const int ConverterEmptyOutputsReported = 10;
    /// <summary>Soniox ends a stream idle for 20 s. A ping every quarter of that keeps it open and finds a dead connection.</summary>
    public static readonly TimeSpan SonioxPingInterval = TimeSpan.FromSeconds(5);
    /// <summary>How long Soniox's own reconnect is tried before a new stream.</summary>
    public static readonly TimeSpan SonioxReconnectWindow = TimeSpan.FromSeconds(10);
    /// <summary>How long «Stop» waits for Soniox's last words before closing the stream itself.</summary>
    public static readonly TimeSpan SonioxFinishTimeout = TimeSpan.FromSeconds(5);
    /// <summary>Audio kept in memory and resent after a drop.</summary>
    public static readonly TimeSpan SonioxResendBuffer = TimeSpan.FromSeconds(60);
    /// <summary>Soniox refuses a context above 8,000 tokens; Ukrainian takes more tokens per character, so a margin.</summary>
    public const int SonioxContextMaxCharacters = 6_000;
    /// <summary>One audio message to Soniox.</summary>
    public static readonly TimeSpan AudioMessageDuration = TimeSpan.FromMilliseconds(100);
    /// <summary>A Soniox stream lasts at most 300 minutes. After this long a new one opens at the next pause…</summary>
    public static readonly TimeSpan SonioxStreamRollover = TimeSpan.FromSeconds(290 * 60);
    /// <summary>…or here, pause or not.</summary>
    public static readonly TimeSpan SonioxStreamForcedRollover = TimeSpan.FromSeconds(298 * 60);
    /// <summary>Neighbor utterances of one channel closer than this are merged.</summary>
    public static readonly TimeSpan UtteranceMergeGap = TimeSpan.FromMilliseconds(1_500);
    /// <summary>Silence from the other side before the "check the sound" hint (§6.3).</summary>
    public static readonly TimeSpan OtherSideSilenceHint = TimeSpan.FromSeconds(30);
    /// <summary>How often recording checks that silence; local, nothing is sent.</summary>
    public static readonly TimeSpan OtherSideSilenceCheckInterval = TimeSpan.FromSeconds(5);
    /// <summary>A "me" utterance this close in time to a "them" one may be its echo.</summary>
    public static readonly TimeSpan EchoWindow = TimeSpan.FromSeconds(5);
    /// <summary>Share of words two utterances must share to count as an echo.</summary>
    public const double EchoWordOverlap = 0.6;
    /// <summary>Shorter utterances ("так", "добре") repeat without any echo.</summary>
    public const int EchoMinimumWords = 3;

    // Voice-activity gate (§2.3 «Silence is not sent»)

    public static readonly TimeSpan GateFrameDuration = TimeSpan.FromMilliseconds(20);
    /// <summary>A frame louder than this (RMS, dBFS) counts as voice.</summary>
    public const double GateVoiceThresholdDbfs = -45.0;
    /// <summary>Voice must last this long to open the gate; a click does not.</summary>
    public static readonly TimeSpan GateMinimumVoice = TimeSpan.FromMilliseconds(60);
    /// <summary>Audio before the first voiced frame, so the first syllable is not cut.</summary>
    public static readonly TimeSpan GatePreRoll = TimeSpan.FromMilliseconds(300);
    /// <summary>Audio kept after the last voiced frame. Soniox asks for ~200 ms of silence before a <c>finalize</c>.</summary>
    public static readonly TimeSpan GateHangover = TimeSpan.FromMilliseconds(500);

    // Search (§3.7 «Search»)

    public const int EmbeddingDimensions = 768;
    /// <summary>Longest input the embedding model takes; a chunk is ~400 tokens.</summary>
    public const int EmbeddingMaxTokens = 512;
    /// <summary>Each index returns this many candidates per result wanted.</summary>
    public const int SearchCandidatesPerResult = 4;
    /// <summary>The Mac's vec0 could not filter by file inside its search; kept so both platforms rank the same candidates.</summary>
    public const int VectorOverfetch = 4;
    /// <summary>Shorter words are not searched; longer ones lose their case ending.</summary>
    public const int MinimumSearchWordLength = 3;
    public const int StemmingMinimumWordLength = 5;
    /// <summary>The constant of reciprocal rank fusion.</summary>
    public const int RankFusionK = 60;

    /// <summary>For price estimates only: a conversation window and summary.</summary>
    public const int EstimateConversationTokens = 5_000;

    // Evaluation (§4.8)

    /// <summary>The right page must be among the selected ones this often.</summary>
    public const double EvaluationRequiredHitRate = 0.95;

    // Costs (§7.4 «Daily limit»)

    public static readonly Money DefaultDailyLimit = Money.FromDollars(5);
    public const double DailyLimitWarningShare = 0.8;
}
