using AgentBridge.Host.Core;
using AgentBridge.Host.Core.Discovery;
using AgentBridge.Host.Core.Parsing;
using AgentBridge.Host.Core.Processes;
using AgentBridge.Host.Delivery.Claude;
using AgentBridge.Host.Delivery.Codex;
using AgentBridge.Host.Delivery.Copilot;
using AgentBridge.Protocol;

namespace AgentBridge.Host.Delivery;

// session.answer for a host: what hello offers, and one answer typed into one session.
public interface ISessionAnswerer
{
    // Whether hello offers sessions.answer now. Asked per hello, so a client sees the
    // current state: agent-ha-bridge starting or stopping changes it.
    bool Available { get; }

    // Whether hello offers sessions.approve: Copilot's permission prompts are approved or
    // denied from other devices here (permissions.remoteApproval on).
    bool ApprovesPermissions => false;

    Task<AnswerResult> AnswerAsync(AnswerRequest request, CancellationToken cancellationToken = default);
}

public sealed class AnswerOptions
{
    // Where Copilot's session-state lives; the same root the session source reads.
    public required string CopilotHome { get; init; }

    // Whether this host can deliver at all. Windows only for now; macOS and Linux (tmux)
    // come later.
    public bool PlatformSupported { get; init; } = OperatingSystem.IsWindows();

    // Why a Codex approval cannot be answered yet, or null. On a migrated machine the host's hook
    // intake must first settle markers left from before it took the spool, any of which may
    // already have been answered at the terminal (HookIntake.ApprovalsUnsettled). Given the
    // registration whose marker would be answered.
    public Func<string, string?>? CodexApprovalsUnsettled { get; init; }

    // How long the transcript is watched for the answer once the keys have gone.
    public TimeSpan ConfirmTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    // How long typed words are given to show on a Copilot session's screen. Not shown by then,
    // their Enter is never pressed, and the person finishes the answer at the machine (#467).
    public TimeSpan WordsWait { get; init; } = TimeSpan.FromSeconds(3);

    // How long a request's outcome is returned again for a resend. The contract says at
    // least 10 minutes.
    public TimeSpan RememberFor { get; init; } = TimeSpan.FromMinutes(15);

    // How long Claude is given to record an answer before its prompt is taken to be on the
    // review screen that needs one more Enter (agent-ha-bridge's Complete-DaemonClaudeAnswer).
    public TimeSpan ClaudeReviewAfter { get; init; } = TimeSpan.FromMilliseconds(1500);

    // The host's own record of prompts already typed into (AttemptLedger), in its profile
    // folder; null keeps it in memory only.
    public string? AttemptLedgerPath { get; init; }

    // The host's permissions.remoteApproval: whether Copilot's permission prompts may be
    // approved or denied from another device. On unless the person turns it off.
    public bool CopilotRemoteApproval { get; init; } = true;

    public TimeProvider Time { get; init; } = TimeProvider.System;
}

// Answers a pending question by typing into the session's own prompt, once, and says what
// happened. The rules, all from the design and agent-ha-bridge:
//   * Never while agent-ha-bridge's daemon is active for this user (G5), checked when
//     the request arrives and again immediately before typing; never into an elevated
//     process.
//   * One answer or reply per session at a time (busy), shared with replies through the
//     DeliveryGate, and one request is typed at most once: its outcome is remembered and
//     returned again for a resend.
//   * One prompt is typed into at most once, whatever the request: the claim is written to
//     the AttemptLedger before the first key, and kept unless nothing was typed.
//   * Immediately before typing, the agent's own record must still show that very prompt
//     unanswered, by its id (stale otherwise, and nothing is typed); a record that cannot
//     be read types nothing.
//   * After typing, delivered only when the transcript records the answer to that call and
//     it is the answer typed; anything else is unconfirmed. Never retried.
// Which prompts each agent can have answered is in docs/host-answers.md.
public sealed class AnswerService : ISessionAnswerer
{
    readonly ISessionSource source;
    readonly IProcessInspector processes;
    readonly IAgentHaBridgeProbe probe;
    readonly ITargetGuard guard;
    readonly IConsoleInjector injector;
    readonly AnswerOptions options;
    readonly Action<string> log;
    readonly DeliveryGate gate;
    readonly OutcomeMemory<AnswerResult> requests;
    readonly AttemptLedger ledger;
    // How to read an unconfirmed request's record again, by request (Recheck), and since when:
    // kept as long as the request's outcome is, and no longer.
    readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, (Func<Task<AnswerResult?>> Read, DateTimeOffset At)> rechecks = new();

    // gate: the one the host's ReplyService shares, so an answer and a reply never type into
    // one session at once; a service of its own when none is given (tests).
    public AnswerService(ISessionSource source, IProcessInspector processes, IAgentHaBridgeProbe probe, ITargetGuard guard,
        IConsoleInjector injector, AnswerOptions options, Action<string>? log = null, DeliveryGate? gate = null)
    {
        this.source = source;
        this.processes = processes;
        this.probe = probe;
        this.guard = guard;
        this.injector = injector;
        this.options = options;
        this.log = log ?? (_ => { });
        this.gate = gate ?? new DeliveryGate();
        requests = new OutcomeMemory<AnswerResult>(options.Time, options.RememberFor);
        ledger = new AttemptLedger(options.AttemptLedgerPath, options.Time);
    }

    public bool Available => options.PlatformSupported && probe.Active() is null;

    public bool ApprovesPermissions => Available && options.CopilotRemoteApproval;

    public Task<AnswerResult> AnswerAsync(AnswerRequest request, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParseExact(request.Request, "D", out var key))
        {
            return Task.FromResult(Refused("request must be a UUID"));
        }
        return requests.Once(key, () => DeliverAsync(request, key), result =>
            log($"answer {key.ToString()[..8]} to {Short(request.Id)}: {result.Outcome.ToString().ToLowerInvariant()}{(result.Reason is null ? "" : $" ({result.Reason})")}"),
            Recheck(key));
    }

    // A resend of a request already settled unconfirmed: what the session has recorded since,
    // read without typing anything, for the same question's own call. So an answer the person
    // submitted at the machine, or the session recorded late, comes back delivered, and one it
    // recorded differently, committed; nothing is ever typed twice, and a newer question is
    // never touched. Null for anything else, which gets its first outcome again.
    Func<AnswerResult, Task<AnswerResult?>> Recheck(Guid key) => async first =>
    {
        if (first.Outcome != AnswerOutcome.Unconfirmed || !rechecks.TryGetValue(key, out var entry)) { return null; }
        AnswerResult? later;
        try { later = await entry.Read(); }
        catch (Exception) { return null; }
        if (later?.Outcome == AnswerOutcome.Delivered) { rechecks.TryRemove(key, out _); }
        return later is null || later == first ? null : later;
    };

    void Recheckable(AnswerRequest request, Func<Task<AnswerResult?>> read)
    {
        var now = options.Time.GetUtcNow();
        foreach (var (old, _) in rechecks.Where(r => now - r.Value.At > options.RememberFor).ToList()) { rechecks.TryRemove(old, out _); }
        rechecks[Guid.Parse(request.Request)] = (read, now);
    }

    async Task<AnswerResult> DeliverAsync(AnswerRequest request, Guid key)
    {
        try
        {
            if (!options.PlatformSupported) { return Refused("answering is not supported on this platform yet; answer at the machine"); }
            if (probe.Active() is { } active) { return Refused(active); }
            var session = source.Get(request.Id);
            if (session is null) { return Stale("the session has ended"); }
            if (session.Question is not { } question || question.Id != request.Question) { return Stale("the session is no longer asking that question"); }
            var permission = session.Agent == AgentKind.Copilot && question.Kind == QuestionKind.Approval;
            if (permission && !options.CopilotRemoteApproval)
            {
                return Refused("approving Copilot permission prompts from another device is turned off on this machine (permissions.remoteApproval); answer at the machine");
            }
            if (question.AnswerAtMachine == true) { return Refused(AtMachine(session.Agent, question)); }
            if (session.Agent is not (AgentKind.Copilot or AgentKind.Claude or AgentKind.Codex))
            {
                return Refused($"answering is not supported for {session.Agent.ToString().ToLowerInvariant()} yet; answer at the machine");
            }
            if (Answers.Check(question, request) is { } invalid) { return Refused(invalid); }

            if (!gate.TryClaim(session.Id, key)) { return Busy(); }
            try
            {
                return session.Agent switch
                {
                    AgentKind.Claude => await ClaudeAsync(session, question, request),
                    AgentKind.Codex => await CodexAsync(session, question, request),
                    _ when permission => await CopilotPermissionAsync(session, question, request),
                    _ => await CopilotAsync(session, question, request),
                };
            }
            finally { gate.Release(session.Id, key); }
        }
        catch (Exception e)
        {
            // Only reached before anything was typed: each agent's path owns its own
            // failures once a key may have gone.
            return Refused($"the host could not answer: {e.Message}");
        }
    }

    static string AtMachine(AgentKind agent, Question question) => question.Kind == QuestionKind.Approval
        ? $"{Name(agent)} permission prompts can only be answered at the machine"
        : $"this {Name(agent)} prompt can only be answered at the machine";

    async Task<AnswerResult> CopilotAsync(Session session, Question question, AnswerRequest request)
    {
        // The session id names a folder; only the agent's own id shape is accepted.
        if (!Guid.TryParseExact(session.Id, "D", out _)) { return Refused("the session's id is not a Copilot session id"); }
        var transcript = Path.Combine(options.CopilotHome, "session-state", session.Id, "events.jsonl");
        if (Target(session, AgentKind.Copilot) is { } unfit) { return unfit; }
        var pid = session.ProcessId!.Value;

        // One answer typed at a time, across sessions, and the slot is taken before the last
        // checks: an answer that waited behind another must find its question still asked,
        // and agent-ha-bridge still stopped, when its own turn comes, not when it arrived.
        // Why the question can no longer be typed into, or null: the last checks before the first
        // key, made again before each later write of a plan typed in parts (TypeWordsApartAsync).
        // Between them the host waits on the screen, and the person may answer at the machine,
        // or a permission prompt open over the form, in the meantime.
        string? StillAsked()
        {
            if (probe.Active() is { } active) { return active; }
            if (source.Get(session.Id)?.Question?.Id != question.Id) { return "the session is no longer asking that question"; }
            var now = CopilotTranscript.Find(transcript, question.Id);
            if (now.Arguments is null || now.Answer is not null || now.SessionEnded) { return "the question was answered or closed while the answer was being typed"; }
            var prompts = CopilotPermissionTranscript.Before(transcript, "");
            if (!prompts.Readable) { return "the session's transcript could no longer be read"; }
            if (prompts.PendingPermissions > 0) { return "Copilot opened another prompt while the answer was being typed"; }
            return Target(session, AgentKind.Copilot)?.Reason;
        }

        await gate.WaitToTypeAsync();
        CopilotPlan plan;
        long from;
        InjectionResult typed;
        string? held;
        var attempt = AttemptLedger.Key("copilot", session.Id, question.Id);
        try
        {
            // Immediately before typing: agent-ha-bridge again, then the question itself, by
            // its tool call id in the transcript, never by how recent anything looks.
            if (probe.Active() is { } active) { return Refused(active); }
            if (source.Get(session.Id)?.Question?.Id != question.Id) { return Stale("the session is no longer asking that question"); }
            var call = CopilotTranscript.Find(transcript, question.Id);
            if (call.Arguments is not { } arguments) { return Stale("the session's transcript no longer shows that question"); }
            if (call.Answer is not null || call.SessionEnded) { return Stale("the question has already been answered"); }
            if (!call.IsMainAgent) { return Refused("the question was asked by a subagent; answer at the machine"); }
            // Keys go to whichever prompt the CLI shows, and a permission dialog (a sub-agent's,
            // say) can be shown over this question, which is the one listed (#173). Read just
            // before typing, since the host's view may be a pass behind.
            var prompts = CopilotPermissionTranscript.Before(transcript, "");
            if (!prompts.Readable) { return Refused("the session's transcript could not be read, so nothing is typed; answer at the machine"); }
            if (prompts.PendingPermissions > 0)
            {
                return Refused("Copilot has more than one prompt waiting, and the screen shows only one of them; answer at the machine");
            }

            var (form, unreadable) = CopilotForm.Read(arguments);
            if (form is null) { return Refused(unreadable!); }
            if (!form.Matches(question)) { return Refused("the question's form reads differently here than the client was shown; answer at the machine"); }
            var (planned, problem) = CopilotPlanner.Plan(form, request);
            if (planned is null) { return Refused(problem!); }
            (plan, from) = (planned, call.ScannedTo);

            if (ledger.Claim(attempt) is { } claimed) { return Refused(claimed); }
            (typed, held) = await TypeWordsApartAsync(session.Id, pid, plan.Keys, StillAsked);
        }
        finally { gate.DoneTyping(); }

        log($"typed into {Short(session.Id)} (pid {pid}): {plan.Keys.Describe()} -> {typed.Status} {typed.Detail}{(held is null ? "" : $"; held before its Enter: {held}")}");
        var seen = new System.Runtime.CompilerServices.StrongBox<DateTimeOffset?>();
        Task<AnswerResult?> Late() => LateCopilotAsync(transcript, question.Id, from, plan, seen);
        AnswerResult result;
        if (Settle(typed, attempt) is { } settled) { result = settled; }
        else if (held is not null)
        {
            // Held before an Enter, perhaps because the question was answered at the machine
            // meanwhile: what the session has recorded says so, if anything.
            AnswerResult? recorded;
            try { recorded = await Late(); }
            catch (Exception) { recorded = null; }
            result = recorded ?? Unconfirmed($"the answer was typed into the prompt but not submitted: {held}, so its Enter was not pressed; finish it at the machine");
        }
        else
        {
            try { result = await ConfirmAsync(transcript, question.Id, from, plan); }
            catch (Exception e) { result = Unconfirmed($"the answer was typed but could not be checked ({e.Message}); check at the machine"); }
        }
        // Unconfirmed is not the end of it, however it came about, an interrupted injection
        // included: the person may submit it at the machine, or the session record it late. A
        // resend of this request then reads the record again, for this question's own call only,
        // and types nothing (Recheck).
        if (result.Outcome == AnswerOutcome.Unconfirmed) { Recheckable(request, Late); }
        return result;
    }

    // The Copilot plan as typed (#467). Words with an Enter after them are typed on their own,
    // and the Enter goes only once the session's screen shows them, which proves the CLI has
    // taken them in as input of their own. An Enter that reaches it together with them is part
    // of one paste, and Copilot's form took it as a new line in a text field: the answer was
    // typed but never submitted, and nothing said so.
    //
    // Whether they show is counted against how often their end showed before they were typed,
    // on the field they go to: the keys before them (the fields before, or the walk that opens
    // Other) go first, on their own, and the count is taken once the screen has changed from how
    // it stood before them and reads the same twice running. The Enter that commits the field
    // before goes alone, after the screen has settled from that field's keys, so the change is
    // the form moving on and not a list's highlight. Counted earlier, the field switch itself
    // would move the count: a label of the new field reading like the words could pass for
    // them, and the same words given to the field before could hide them.
    //
    // It fails closed. An Enter sent into a screen nobody has read is how #467 happened, so a
    // plan with words is typed only into a screen the host can read (nothing is typed otherwise),
    // and words or a field that do not show on it within WordsWait are left as they are: their
    // Enter, and anything after them, is never pressed, and the answer is reported inserted, for
    // the person to finish at the machine. Every write after the first follows a wait on the
    // screen, so the question is checked again (stillAsked) before each, and a change stops it
    // in the same way. Held says why; null when every key went.
    async Task<(InjectionResult Result, string? Held)> TypeWordsApartAsync(string sessionId, int pid, KeyPlan plan, Func<string?> stillAsked)
    {
        // Words that leave nothing to look for once white space and line drawing are set aside
        // could never be seen, so their Enter would never go: refused before any key, for the
        // answer to be changed, rather than typed and left.
        if (plan.Sends.Any(s => IsWords(s) && WordsOnScreen.Tail(s.Text).Length == 0))
        {
            return (new InjectionResult(InjectionStatus.NothingTyped,
                "the answer's words are only spaces and line-drawing characters, which the host cannot pick out on the session's screen to see that the CLI has them before it submits them; change the answer, or answer at the machine"), null);
        }
        if (plan.Sends.Any(IsWords) && await ReadRowsAsync(pid) is null)
        {
            return (new InjectionResult(InjectionStatus.NothingTyped,
                "the host could not read the session's screen, which it needs to see typed words before it submits them; answer at the machine"), null);
        }
        var pending = new List<KeySend>();
        var typedAny = false;
        // Stopped here: nothing more goes. Held once anything has been typed; nothing typed, and
        // the prompt free to be answered again, otherwise.
        (InjectionResult, string?) Stop(string why) => typedAny
            ? (new InjectionResult(InjectionStatus.Typed, "ok"), why)
            : (new InjectionResult(InjectionStatus.NothingTyped, $"{why}; answer at the machine"), null);
        foreach (var send in plan.Sends)
        {
            if (!IsWords(send)) { pending.Add(send); continue; }
            var tail = WordsOnScreen.Tail(send.Text);
            int before;
            if (pending.Count > 0)
            {
                // The field before the words is committed by an Enter: its keys go first without
                // it, and the Enter alone once the screen has settled from them, so the change
                // looked for next is the Enter's, the form moving to the words' field, not an
                // option list's highlight repainting. Other's walk has no Enter: the change it
                // makes is Other opening.
                var commit = pending[^1].Enter ? pending[^1] : null;
                var first = commit is null ? pending : pending.GetRange(0, pending.Count - 1);
                if (commit is { Text.Length: > 0 }) { first.Add(commit with { Enter = false, EnterDelayMs = 0, PauseAfterMs = 0 }); }
                var shown = await ReadRowsAsync(pid);
                if (shown is null) { return Stop("the session's screen could no longer be read"); }
                if (first.Count > 0)
                {
                    if (stillAsked() is { } gone) { return Stop(gone); }
                    var keys = await TypeAsync(pid, new KeyPlan(first));
                    if (keys.Status != InjectionStatus.Typed) { return (AfterPart(keys, typedAny), null); }
                    typedAny = true;
                    if (commit is not null)
                    {
                        var (settled, unsettled) = await SettledAsync(pid);
                        if (settled is null)
                        {
                            log($"the screen of {Short(sessionId)} (pid {pid}) did not settle before the field's Enter: {unsettled}; nothing more is typed");
                            return Stop(unsettled!);
                        }
                        shown = settled;
                    }
                }
                if (commit is not null)
                {
                    if (stillAsked() is { } moved) { return Stop(moved); }
                    var enter = await TypeAsync(pid, new KeyPlan([new KeySend("", true, commit.EnterDelayMs, commit.PauseAfterMs)]));
                    if (enter.Status != InjectionStatus.Typed) { return (AfterPart(enter, typedAny), null); }
                    typedAny = true;
                }
                pending = [];
                var (field, why) = await FieldShownAsync(pid, shown, tail);
                if (field is null)
                {
                    log($"the field the words go to in {Short(sessionId)} (pid {pid}) did not show: {why}; nothing more is typed");
                    return Stop(why!);
                }
                before = field.Value;
            }
            else
            {
                if (await CountOnScreenAsync(pid, tail) is not { } count) { return Stop("the session's screen could no longer be read"); }
                before = count;
            }
            if (stillAsked() is { } changed) { return Stop(changed); }
            var words = await TypeAsync(pid, new KeyPlan([send with { Enter = false, EnterDelayMs = 0, PauseAfterMs = 0 }]));
            if (words.Status != InjectionStatus.Typed) { return (AfterPart(words, typedAny), null); }
            typedAny = true;
            if (!await AwaitOnScreenAsync(pid, tail, before))
            {
                log($"the words typed into {Short(sessionId)} (pid {pid}) did not show on its screen within {options.WordsWait.TotalSeconds:0.#} s; their Enter is not pressed");
                return (words, $"the words did not show on the session's screen within {options.WordsWait.TotalSeconds:0.#} seconds");
            }
            if (stillAsked() is { } answered) { return Stop(answered); }
            pending.Add(new KeySend("", true, send.EnterDelayMs, send.PauseAfterMs));
        }
        if (pending.Count == 0) { return (new InjectionResult(InjectionStatus.Typed, "ok"), null); }
        if (typedAny && stillAsked() is { } last) { return Stop(last); }
        var rest = await TypeAsync(pid, new KeyPlan(pending));
        return (AfterPart(rest, typedAny), null);
    }

    static bool IsWords(KeySend send) => send.Enter && CopilotPlanner.HasWords(send.Text);

    // Nothing typed by a later part of a plan whose earlier part went is not nothing typed.
    static InjectionResult AfterPart(InjectionResult result, bool typedAny) =>
        typedAny && result.Status == InjectionStatus.NothingTyped
            ? new InjectionResult(InjectionStatus.Interrupted, $"{result.Detail}, after part of the answer was typed")
            : result;

    // The session's screen, or null when it cannot be read.
    async Task<IReadOnlyList<string>?> ReadRowsAsync(int pid)
    {
        try { return (await injector.ReadScreenAsync(pid)).Rows; }
        catch (Exception) { return null; }
    }

    // How often the words' end shows on the session's screen, or null when it cannot be read.
    async Task<int?> CountOnScreenAsync(int pid, string tail) =>
        await ReadRowsAsync(pid) is { } rows ? WordsOnScreen.Count(rows, tail) : null;

    // The screen once two reads running are the same, within WordsWait; null, and why, if not.
    async Task<(IReadOnlyList<string>? Rows, string? Why)> SettledAsync(int pid)
    {
        var started = options.Time.GetTimestamp();
        IReadOnlyList<string>? last = null;
        while (true)
        {
            if (await ReadRowsAsync(pid) is not { } rows) { return (null, "the session's screen could no longer be read"); }
            if (last is not null && rows.SequenceEqual(last)) { return (rows, null); }
            last = rows;
            if (options.Time.GetElapsedTime(started) >= options.WordsWait)
            {
                return (null, $"the session's screen did not settle within {options.WordsWait.TotalSeconds:0.#} seconds");
            }
            await Task.Delay(options.PollInterval, options.Time);
        }
    }

    // How often the words' end shows on the field they go to: once the screen has changed from
    // how it stood before the keys that open that field, and reads the same count twice running.
    // Null, and why, if that does not happen within WordsWait or the screen cannot be read.
    async Task<(int? Count, string? Why)> FieldShownAsync(int pid, IReadOnlyList<string> shown, string tail)
    {
        var started = options.Time.GetTimestamp();
        int? last = null;
        while (true)
        {
            if (await ReadRowsAsync(pid) is not { } rows) { return (null, "the session's screen could no longer be read"); }
            if (!rows.SequenceEqual(shown))
            {
                var count = WordsOnScreen.Count(rows, tail);
                if (count == last) { return (count, null); }
                last = count;
            }
            if (options.Time.GetElapsedTime(started) >= options.WordsWait)
            {
                return (null, $"the field the words go to did not show on the session's screen within {options.WordsWait.TotalSeconds:0.#} seconds");
            }
            await Task.Delay(options.PollInterval, options.Time);
        }
    }

    // Whether the words' end shows once more than it did before they were typed, within WordsWait.
    async Task<bool> AwaitOnScreenAsync(int pid, string tail, int before)
    {
        var started = options.Time.GetTimestamp();
        while (true)
        {
            if (await CountOnScreenAsync(pid, tail) is { } now && now > before) { return true; }
            if (options.Time.GetElapsedTime(started) >= options.WordsWait) { return false; }
            await Task.Delay(options.PollInterval, options.Time);
        }
    }

    // A Copilot answer reported unconfirmed, read again: delivered once its call records the
    // answer typed; committed if it records another; null while nothing new. A record whose
    // completion has not followed it is given CompletionGrace from when a read first found it,
    // as ConfirmAsync gives it, so a completion saying the call failed can still be seen; that
    // wait is part of the read, so one resend (a client asks once per reconnect) is enough, and
    // after it the record alone decides, as it does there.
    async Task<AnswerResult?> LateCopilotAsync(string transcript, string toolCallId, long from, CopilotPlan plan, System.Runtime.CompilerServices.StrongBox<DateTimeOffset?> seen)
    {
        while (true)
        {
            var state = CopilotTranscript.Since(transcript, toolCallId, from);
            if (state.Answer is not { } record) { return null; }
            if (!record.Completed)
            {
                var now = options.Time.GetUtcNow();
                DateTimeOffset first;
                lock (seen) { first = seen.Value ??= now; }
                if (now - first < CompletionGrace)
                {
                    await Task.Delay(options.PollInterval, options.Time);
                    continue;
                }
            }
            var (matched, reason) = CopilotVerifier.Check(plan, record);
            return matched ? new AnswerResult(AnswerOutcome.Delivered) : Unconfirmed($"{reason}; check at the machine", AnswerStage.Committed);
        }
    }

    // How long a recorded answer waits for its call's completion, which says whether it failed.
    static readonly TimeSpan CompletionGrace = TimeSpan.FromSeconds(1);

    // Watches the transcript, from where it stood before the keys went, for the answer to
    // this tool call.
    async Task<AnswerResult> ConfirmAsync(string transcript, string toolCallId, long from, CopilotPlan plan)
    {
        var started = options.Time.GetTimestamp();
        TimeSpan? firstSeen = null;
        while (true)
        {
            var elapsed = options.Time.GetElapsedTime(started);
            var state = CopilotTranscript.Since(transcript, toolCallId, from);
            if (state.Answer is { } record)
            {
                // Current builds write the structured answer and the call's completion side by
                // side. A form is confirmed only by its structured answer, so it waits for that
                // up to the timeout; and the completion says whether the call failed, so a
                // moment is allowed for it to follow.
                var grace = elapsed - (firstSeen ??= elapsed) < CompletionGrace;
                var wait = elapsed < options.ConfirmTimeout
                    && ((record.HumanContent is null && plan.Text is null) || (!record.Completed && grace));
                if (!wait)
                {
                    var (matched, reason) = CopilotVerifier.Check(plan, record);
                    return matched ? new AnswerResult(AnswerOutcome.Delivered) : Unconfirmed($"{reason}; check at the machine", AnswerStage.Committed);
                }
            }
            else if (state.SessionEnded) { return Unconfirmed("the session ended before it recorded an answer; check at the machine"); }
            else if (elapsed >= options.ConfirmTimeout)
            {
                return Unconfirmed(NotRecorded);
            }
            await Task.Delay(options.PollInterval, options.Time);
        }
    }

    // A Copilot permission prompt: approve once or deny, never anything that grants more. This
    // goes beyond agent-ha-bridge, which only ever mirrored these prompts. The question id
    // names the request and what the client was shown (CopilotPermissionPrompt), so:
    //   * immediately before typing, the transcript must show that request still waiting,
    //     reading exactly as shown, and nothing else waiting that the screen could be showing
    //     instead (stale or refused otherwise);
    //   * the option is found on the screen by its label, and the key goes only if that row
    //     still reads so when it is typed (the worker checks it in the same attach);
    //   * delivered only when the transcript records that request approved, or denied with no
    //     message; anything else is unconfirmed. Never retried.
    async Task<AnswerResult> CopilotPermissionAsync(Session session, Question question, AnswerRequest request)
    {
        if (!Guid.TryParseExact(session.Id, "D", out _)) { return Refused("the session's id is not a Copilot session id"); }
        if (CopilotPermissionPrompt.ParseQuestionId(question.Id) is not { } parsed) { return Refused("this Copilot permission prompt can only be answered at the machine"); }
        var (requestId, digest) = parsed;
        if (Decision(request.Fields) is not { } approve) { return Refused("an approval is answered with decision approve or deny"); }
        var transcript = Path.Combine(options.CopilotHome, "session-state", session.Id, "events.jsonl");
        if (Target(session, AgentKind.Copilot) is { } unfit) { return unfit; }
        var pid = session.ProcessId!.Value;
        var decision = approve ? "approve" : "deny";

        await gate.WaitToTypeAsync();
        KeyPlan keys;
        long from;
        InjectionResult typed;
        var attempt = AttemptLedger.Key("copilot", session.Id, question.Id);
        try
        {
            if (probe.Active() is { } active) { return Refused(active); }
            if (source.Get(session.Id)?.Question?.Id != question.Id) { return Stale("the session is no longer asking for that permission"); }
            var state = CopilotPermissionTranscript.Before(transcript, requestId);
            if (!state.Readable) { return Refused("the session's transcript could not be read, so nothing is typed; answer at the machine"); }
            if (state.Request is not { } pending) { return Stale("Copilot is no longer asking for that permission"); }
            if (!string.Equals(pending.Digest, digest, StringComparison.Ordinal)) { return Stale("Copilot's permission prompt reads differently from what was shown"); }
            if (pending.AtMachine is { } why) { return Refused($"{why} can only be answered at the machine"); }
            if (state.PendingPermissions + state.PendingAsks > 1)
            {
                return Refused("Copilot has more than one prompt waiting, and the screen shows only one of them; answer at the machine");
            }

            ConsoleScreen screen;
            try { screen = await injector.ReadScreenAsync(pid); }
            catch (Exception e) { return Refused($"the host could not read the session's screen ({e.Message}); answer at the machine"); }
            if (screen.Rows is not { } rows) { return Refused(screen.Problem ?? "the host could not read the session's screen; answer at the machine"); }
            var (choice, problem) = CopilotPermissionScreen.Locate(rows, approve, pending.Probes);
            if (choice is null) { return Refused($"{problem}; answer at the machine"); }
            // Again after the screen was read: what is on it is this request only if this
            // request was still the one waiting once it had been read.
            var after = CopilotPermissionTranscript.Before(transcript, requestId);
            if (!after.Readable) { return Refused("the session's transcript could not be read, so nothing is typed; answer at the machine"); }
            if (after.Request is not { } still || !string.Equals(still.Digest, digest, StringComparison.Ordinal)) { return Stale("Copilot is no longer asking for that permission"); }
            if (after.PendingPermissions + after.PendingAsks > 1)
            {
                return Refused("Copilot has more than one prompt waiting, and the screen shows only one of them; answer at the machine");
            }
            keys = new KeyPlan([new KeySend(choice.Key, false, 0, 0, choice.Hold)]);
            from = after.ScannedTo;

            if (ledger.Claim(attempt) is { } claimed) { return Refused(claimed); }
            typed = await TypeAsync(pid, keys);
        }
        finally { gate.DoneTyping(); }

        log($"typed {decision} into {Short(session.Id)} (pid {pid}) for permission {Short(requestId)}: {keys.Describe()} -> {typed.Status} {typed.Detail}");
        if (Settle(typed, attempt) is { } settled) { return settled; }
        try { return await ConfirmPermissionAsync(transcript, requestId, from, approve); }
        catch (Exception e) { return Unconfirmed($"the {decision} was typed but could not be checked ({e.Message}); check at the machine"); }
    }

    async Task<AnswerResult> ConfirmPermissionAsync(string transcript, string requestId, long from, bool approve)
    {
        var started = options.Time.GetTimestamp();
        while (true)
        {
            var result = CopilotPermissionTranscript.Since(transcript, requestId, from);
            if (result.Kind is { } kind)
            {
                if (approve ? kind == "approved" : (kind == "denied-interactively-by-user" && !result.Feedback) || (kind == "cancelled" && result.StoppedAfter))
                {
                    return new AnswerResult(AnswerOutcome.Delivered);
                }
                // A cancel is a denial only once the person's abort of the turn follows it, which
                // Copilot writes a few milliseconds later; until then, look again.
                if (!approve && kind == "cancelled" && options.Time.GetElapsedTime(started) < options.ConfirmTimeout)
                {
                    await Task.Delay(options.PollInterval, options.Time);
                    continue;
                }
                return Unconfirmed($"Copilot recorded the request as {(kind.Length == 0 ? "answered" : kind)}{(result.Feedback ? " with a message" : "")}, not {(approve ? "approved" : "denied")}; check at the machine", AnswerStage.Committed);
            }
            if (result.SessionEnded) { return Unconfirmed("the session ended before it recorded an answer; check at the machine"); }
            if (options.Time.GetElapsedTime(started) >= options.ConfirmTimeout)
            {
                return Unconfirmed(NotRecorded);
            }
            await Task.Delay(options.PollInterval, options.Time);
        }
    }

    static bool? Decision(IReadOnlyDictionary<string, System.Text.Json.JsonElement>? fields) =>
        fields is not null && fields.TryGetValue("decision", out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String
            ? value.GetString() switch { "approve" => true, "deny" => false, _ => null }
            : null;

    // Claude Code's AskUserQuestion, keyed by its tool_use id in the session's transcript.
    async Task<AnswerResult> ClaudeAsync(Session session, Question question, AnswerRequest request)
    {
        if (source.Files(session.Id)?.Transcript is not { Length: > 0 } transcript) { return Refused("the session's transcript is not known; answer at the machine"); }
        if (Target(session, AgentKind.Claude) is { } unfit) { return unfit; }
        var pid = session.ProcessId!.Value;

        await gate.WaitToTypeAsync();
        ClaudePlan plan;
        long from;
        InjectionResult typed;
        var attempt = AttemptLedger.Key("claude", session.Id, question.Id);
        try
        {
            if (probe.Active() is { } active) { return Refused(active); }
            if (source.Get(session.Id)?.Question?.Id != question.Id) { return Stale("the session is no longer asking that question"); }
            var call = ClaudeTranscript.Find(transcript, question.Id);
            if (!call.Readable) { return Refused("the session's transcript could not be read, so nothing is typed; answer at the machine"); }
            if (call.Input is not { } input) { return Stale("the session's transcript no longer shows that question"); }
            if (call.Answer is not null || call.Interrupted) { return Stale("the question has already been answered"); }
            if (!call.IsMainAgent) { return Refused("the question was asked by a subagent; answer at the machine"); }

            var (form, unreadable) = ClaudeForm.Read(input);
            if (form is null) { return Refused(unreadable!); }
            if (!form.Matches(question)) { return Refused("the question's form reads differently here than the client was shown; answer at the machine"); }
            var (planned, problem) = ClaudePlanner.Plan(form, request);
            if (planned is null) { return Refused(problem!); }
            (plan, from) = (planned, call.ScannedTo);

            if (ledger.Claim(attempt) is { } claimed) { return Refused(claimed); }
            typed = await TypeAsync(pid, plan.Keys);
        }
        finally { gate.DoneTyping(); }

        log($"typed into {Short(session.Id)} (pid {pid}): {plan.Keys.Describe()} -> {typed.Status} {typed.Detail}");
        AnswerResult result;
        if (Settle(typed, attempt) is { } settled) { result = settled; }
        else
        {
            try { result = await ConfirmClaudeAsync(session.Id, pid, transcript, question.Id, from, plan); }
            catch (Exception e) { result = Unconfirmed($"the answer was typed but could not be checked ({e.Message}); check at the machine"); }
        }
        if (result.Outcome == AnswerOutcome.Unconfirmed)
        {
            Recheckable(request, () => Task.FromResult(LateClaude(transcript, question.Id, from, plan)));
        }
        return result;
    }

    // A Claude answer reported unconfirmed, read again, as LateCopilot.
    static AnswerResult? LateClaude(string transcript, string toolUseId, long from, ClaudePlan plan)
    {
        if (ClaudeTranscript.Since(transcript, toolUseId, from).Answer is not { } record) { return null; }
        var (matched, reason) = ClaudeVerifier.Check(plan, record);
        return matched ? new AnswerResult(AnswerOutcome.Delivered) : Unconfirmed($"{reason}; check at the machine", AnswerStage.Committed);
    }

    // Watches the transcript for the call's tool_result. Claude can end on a review screen
    // that needs one more Enter, so a question still unanswered after ClaudeReviewAfter gets
    // exactly one, as agent-ha-bridge presses it: never a second, and never once anything
    // has been recorded for the call.
    async Task<AnswerResult> ConfirmClaudeAsync(string sessionId, int pid, string transcript, string toolUseId, long from, ClaudePlan plan)
    {
        var started = options.Time.GetTimestamp();
        var reviewed = false;
        while (true)
        {
            var elapsed = options.Time.GetElapsedTime(started);
            var state = ClaudeTranscript.Since(transcript, toolUseId, from);
            if (state.Answer is { } record)
            {
                var (matched, reason) = ClaudeVerifier.Check(plan, record);
                return matched ? new AnswerResult(AnswerOutcome.Delivered) : Unconfirmed($"{reason}; check at the machine", AnswerStage.Committed);
            }
            if (state.Interrupted) { return Unconfirmed("the question was interrupted at the machine before Claude recorded an answer; check at the machine"); }
            if (elapsed >= options.ConfirmTimeout)
            {
                return Unconfirmed(NotRecorded);
            }
            if (!reviewed && elapsed >= options.ClaudeReviewAfter)
            {
                reviewed = true;
                await SubmitReviewAsync(sessionId, pid, transcript, toolUseId, from);
            }
            await Task.Delay(options.PollInterval, options.Time);
        }
    }

    async Task SubmitReviewAsync(string sessionId, int pid, string transcript, string toolUseId, long from)
    {
        await gate.WaitToTypeAsync();
        try
        {
            // The same last checks as the answer itself: an Enter typed now goes wherever the
            // session's input is, so not while agent-ha-bridge runs, and not once the call is
            // answered or the turn is over.
            if (probe.Active() is not null) { return; }
            var state = ClaudeTranscript.Since(transcript, toolUseId, from);
            if (!state.Readable || state.Answer is not null || state.Interrupted) { return; }
            if (!processes.GetAgentProcesses(AgentKind.Claude).Any(p => p.Id == pid) || guard.Refuse(pid) is not null) { return; }
            var enter = new KeyPlan([new KeySend("", true, 0, 0)]);
            var result = await TypeAsync(pid, enter);
            log($"pressed Enter on Claude's review screen in {Short(sessionId)} (pid {pid}) -> {result.Status} {result.Detail}");
        }
        finally { gate.DoneTyping(); }
    }

    // A Codex approval, keyed by the generation agent-ha-bridge's hook wrote into its
    // marker (DecisionId). The marker is the gate, read afresh immediately before typing:
    // the same generation, readable, and never already attempted by agent-ha-bridge.
    async Task<AnswerResult> CodexAsync(Session session, Question question, AnswerRequest request)
    {
        if (question.Kind != QuestionKind.Approval) { return Refused("this Codex prompt can only be answered at the machine"); }
        if (source.Files(session.Id)?.Registration is not { Length: > 0 } registration) { return Refused("the session's approval record is not known; answer at the machine"); }
        if (Target(session, AgentKind.Codex) is { } unfit) { return unfit; }
        var pid = session.ProcessId!.Value;
        var (keys, decision, problem) = CodexApproval.Plan(request.Fields);
        if (keys is null) { return Refused(problem!); }

        await gate.WaitToTypeAsync();
        InjectionResult typed;
        var attempt = AttemptLedger.Key("codex", session.Id, question.Id);
        try
        {
            if (probe.Active() is { } active) { return Refused(active); }
            if (options.CodexApprovalsUnsettled?.Invoke(registration) is { } unsettled) { return Refused(unsettled); }
            if (source.Get(session.Id)?.Question?.Id != question.Id) { return Stale("the session is no longer asking for that approval"); }
            var marker = ApprovalMarkerRead.Read(registration, session.Id);
            switch (marker.State)
            {
                case ApprovalMarkerState.Absent: return Stale("Codex is no longer asking for that approval");
                case ApprovalMarkerState.Unreadable: return Refused("Codex's approval record could not be read, so nothing is typed; answer at the machine");
            }
            if (!string.Equals(marker.DecisionId, question.Id, StringComparison.Ordinal)) { return Stale("Codex is asking for a different approval now"); }
            if (marker.Attempted) { return Refused("agent-ha-bridge has already typed an answer into this approval, and it is never typed again; check at the machine"); }

            if (ledger.Claim(attempt) is { } claimed) { return Refused(claimed); }
            typed = await TypeAsync(pid, keys);
        }
        finally { gate.DoneTyping(); }

        log($"typed {decision} into {Short(session.Id)} (pid {pid}): {keys.Describe()} -> {typed.Status} {typed.Detail}");
        if (Settle(typed, attempt) is { } settled) { return settled; }
        return Unconfirmed($"typed {decision}, but Codex records nothing that says how an approval was answered, so it cannot be confirmed; check at the machine");
    }

    // The session's process is still the live agent process and may be typed into.
    AnswerResult? Target(Session session, AgentKind agent)
    {
        if (session.ProcessId is not { } pid) { return Refused("the session's process is not known; answer at the machine"); }
        if (!processes.GetAgentProcesses(agent).Any(p => p.Id == pid)) { return Stale("the session's process has ended"); }
        return guard.Refuse(pid) is { } refused ? Refused(refused) : null;
    }

    async Task<InjectionResult> TypeAsync(int pid, KeyPlan keys)
    {
        try { return await injector.InjectAsync(pid, keys); }
        catch (Exception e)
        {
            return new InjectionResult(InjectionStatus.Interrupted, $"the injector failed while typing ({e.Message})");
        }
    }

    // What typing came to, when that is already the outcome: nothing typed (refused, and the
    // prompt may be answered again) or keys that may have landed (unconfirmed).
    AnswerResult? Settle(InjectionResult typed, string attempt)
    {
        switch (typed.Status)
        {
            case InjectionStatus.NothingTyped:
                ledger.Release(attempt);
                return Refused(typed.Detail);
            case InjectionStatus.Interrupted:
                return Unconfirmed($"{typed.Detail}; part of the answer may have reached the session, so check at the machine");
            default:
                return null;
        }
    }

    static string Name(AgentKind agent) => agent switch
    {
        AgentKind.Claude => "Claude",
        AgentKind.Codex => "Codex",
        _ => "Copilot",
    };

    static string Short(string id) => id.Length > 8 ? id[..8] : id;

    // Typed, and nothing recorded: the keys reached the prompt, but whether they were submitted
    // is not known. The owner's form answer in #467 was exactly that, its last Enter taken as a
    // new line in the words.
    string NotRecorded => $"the answer was typed into the prompt, but the session did not record an answer within {options.ConfirmTimeout.TotalSeconds:0} seconds, so it may not have been submitted; check at the machine";

    static AnswerResult Refused(string reason) => new(AnswerOutcome.Refused, reason);
    static AnswerResult Stale(string reason) => new(AnswerOutcome.Stale, reason);
    static AnswerResult Busy() => new(AnswerOutcome.Busy, "another answer or reply to this session is being delivered");
    // Every unconfirmed answer was typed, at least in part; it is committed only once the session
    // has recorded something for that very question.
    static AnswerResult Unconfirmed(string reason, AnswerStage stage = AnswerStage.Inserted) => new(AnswerOutcome.Unconfirmed, reason, stage);
}

// macOS and Linux, until delivery through tmux exists: hello never offers sessions.answer,
// and an answer sent anyway is refused without touching anything.
public sealed class UnsupportedPlatformAnswerer : ISessionAnswerer
{
    public bool Available => false;

    public Task<AnswerResult> AnswerAsync(AnswerRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(new AnswerResult(AnswerOutcome.Refused, "answering is not supported on this platform yet; answer at the machine"));
}
