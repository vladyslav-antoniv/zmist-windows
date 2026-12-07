using Zmist.Core.Costs;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Answers;

/// <summary>
/// The words Zmist says to the models, word for word as on the Mac (tests/Golden/mac/prompts).
/// Kept together so a change to the shared Haiku prefix is visible as a change to both requests
/// that use it.
/// </summary>
public static class Prompts
{
    /// <summary>[1] of 1.0 spec §4.5: the shared instruction. It holds no task, so the quick answer and page selection can share it byte for byte.</summary>
    public const string SharedHaikuInstruction =
        "You help a person during a live call. You see the space they set up, the maps of their files, the full text of some files, and the conversation so far. Page text is tagged ⟦f<file>:<page>⟧. Never invent a page, a number or a quote: only what the text below says counts as the materials. Answer in the language the conversation is in.";

    public static string SpaceText(Space space) => $"Space: {space.Description}\nAbout me here: {space.AboutMe}";

    public static string QuickTask(string question) =>
        "Task: the person pressed a key to get help with what is being discussed right now. Find the latest question or request in the conversation above, whoever said it; it may be a few lines before the end, and the last lines may be mere reactions. Answer it in two parts.\n"
        + "First, the answer in one or two short sentences, at most 30 words, close to what the materials say. If you used pages, end this part with their tags, for example ⟦f1:12⟧⟦f2:4⟧. If the materials do not cover it, say so in a few words.\n"
        + $"Then start a new line with {SpokenPart.Marker} and write one or two complete sentences, at most 25 words, that tell the same thing the way the person would say it out loud to a teacher or a colleague: in the first person, in plain, natural spoken words, clear and confident, with no filler and no tags. Keep it polite: no slang and no swearing, even when the conversation itself has them.\n"
        + "Never describe the conversation, never say who said or confirmed what, never say that something is not a question, and never mention this task: just give the answer.\n"
        + $"The line the key was pressed after: {question}";

    public static string SelectionTask(string question) =>
        $"Task: name up to {Budgets.SelectionMaxPages} pages where the answer to the latest question or request in the lines below is, most useful first, as tags separated by commas, for example f1:12,f1:15,f2:4. Write only the tags, or nothing if no page helps.\n"
        + $"Lines: {question}";

    public const string WorkToolsInstruction =
        "You can read the user's Jira, Confluence and Figma with the work tools, read-only. Use them only when the question is about a ticket, a page or a design, and give the link to what you read.";

    public static readonly string DetailedInstruction =
        $"You help a person during a live call with a detailed answer they will read and say in their own words. Write a one-sentence conclusion, then 3–5 short points. After the points, start a new line with {SpokenPart.Marker} and write one or two complete sentences, at most 25 words, that tell the conclusion the way the person would say it out loud to a teacher or a colleague: in the first person, in plain, natural spoken words, clear and confident, with no filler. Keep it polite: no slang and no swearing, even when the conversation itself has them. Answer what is asked or discussed; never describe the conversation or say who said what. Write from the pages you are given, citing them; never cite or quote anything that is not in them. If the pages do not cover the question, say \"the pages I read don't cover this\" and mark anything further as general knowledge. Answer in the language the conversation is in.";

    public static string DetailedQuestion(string question) =>
        "The line the key was pressed after is below. If it is only a reaction, answer the latest question or request in the conversation above, whoever said it.\n"
        + question;

    /// <summary>Later requests carry only a mention of a screenshot (1.0 spec §4.7).</summary>
    public const string EarlierScreenshot = "Earlier in the call the user shared a screenshot; it is not shown again.";

    public const string SummaryInstruction =
        "You keep a running summary of a live call for an assistant that will only see this summary plus the last minutes. Keep names, numbers, decisions and open questions. Write in the language of the conversation, at most a few paragraphs.";

    public const string AfterCallSummaryInstruction =
        "The call below has ended. Write its summary as 3 to 5 short bullet points, each starting with \"• \": what was asked and answered, what was decided, what is still open. Keep names and numbers exact. Write in the language of the conversation. Nothing else.";

    public static string AfterCallSummaryTask(string earlier, string transcript) =>
        earlier.Length == 0
            ? $"Conversation:\n{transcript}"
            : $"Earlier part, summarized:\n{earlier}\n\nThe rest of the conversation:\n{transcript}";

    public static string SummaryTask(string previous, string transcript) =>
        $"Summary so far:\n{(previous.Length == 0 ? "(none)" : previous)}\n\nNew part of the conversation:\n{transcript}\n\nWrite the updated summary.";

    public static string SummaryHeader(string summary) => $"Earlier in the conversation (summary):\n{summary}";

    public static string TranscriptHeader(string transcript) => $"The conversation, most recent last:\n{transcript}";
}

/// <summary>The prompts of file preparation (1.0 spec §3.3 steps 6 and 8), word for word as on the Mac.</summary>
public static class PreparationPrompts
{
    public const string Describe =
        "This is one page of the user's file. In 2–5 sentences, say what the picture shows: the kind of picture, what is labeled, the numbers and relations that matter. Write in the language of the page. Write only the description.";

    public const string Transcribe =
        "This is a scanned page. Transcribe all of its text verbatim, keeping line breaks and tables as text. Then, if there is a picture, add one line starting with \"Picture:\" that says what it shows. Write nothing else.";

    public const string Map =
        "Write a map of the file below so another model can find pages in it. Use exactly these line forms and nothing else:\n"
        + "FILE: <what the file is, one line, with the page count>\n"
        + "SECTION: p. <first>–<last> · <what this part covers>\n"
        + "PAGE: p. <n> · <what is on the page, about 15 words>\n"
        + "One SECTION line per part of the file, one PAGE line for every page given. Write in the language of the file. Never answer questions about the file; only map it.";
}
