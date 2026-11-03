using System.Text.Json;
using AgentBridge.Host;
using AgentBridge.Host.Core;
using AgentBridge.Host.Delivery;
using AgentBridge.Protocol;
using AgentBridge.Transport;
using AgentBridge.Transport.Tests;
using Xunit;

// session.answer end to end: a fixture Copilot session asking a question, read by the real
// SessionSource, answered by a client through the in-process relay, delivered by the real
// AnswerService into a fake injector that plays the CLI: it writes what the session would
// record into the transcript. Real keys into a real console are InjectorIntegrationTests.
[Trait("Category", "Network")]
public sealed class AnswerFlowTests : IAsyncLifetime
{
    const string Id = "88888888-8888-4888-8888-888888888888";
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    readonly Fixture f = new();
    readonly FakeProbe probe = new();
    readonly FakeInjector injector = new();
    TestRelay relay = null!;
    SessionSource source = null!;
    Device host = null!;
    Device client = null!;
    string events = "";
    int second = 10;

    public async Task InitializeAsync()
    {
        events = f.CopilotSession(Id, 100, name: "Asking session");
        Fixture.Append(events, Copilot.User("go", 1), Copilot.TurnStart(2), Ask("q1", 3));
        f.Processes.Run(AgentKind.Copilot, 100);
        source = new SessionSource(f.Options(), f.Processes, TimeProvider.System);
        await source.RefreshAsync();
        relay = await TestRelay.StartAsync();
        var token = relay.TokenFor(1, "octo");
        host = await relay.ConnectAsync(token, "Test host", "host");
        host.Hub.JsonOptions = ProtocolJson.Options;
        client = await relay.ConnectAsync(token, "Phone", "pwa");
        Serve(Answerer());
    }

    public async Task DisposeAsync()
    {
        await relay.DisposeAsync();
        await source.DisposeAsync();
        f.Dispose();
    }

    AnswerService Answerer(bool platform = true, bool remoteApproval = true) => new(source, f.Processes, probe, new NoGuard(), injector, new AnswerOptions
    {
        CopilotHome = f.CopilotHome,
        PlatformSupported = platform,
        CopilotRemoteApproval = remoteApproval,
        ConfirmTimeout = TimeSpan.FromSeconds(2),
        PollInterval = TimeSpan.FromMilliseconds(25),
    });

    void Serve(ISessionAnswerer answers) =>
        host.Hub.Handler = new SessionService(source, new MachineInfo("host-id", "Test host", "windows", "0.1.0"), answers: answers) { ReadOnly = () => probe.Reason }.HandleAsync;

    static string Ask(string id, int s) => Copilot.ToolStart(id, "ask_user", new
    {
        message = "Which one?",
        requestedSchema = new { properties = new { pick = new { type = "string", @enum = new[] { "a", "b", "c" } } }, required = new[] { "pick" } },
    }, s);

    string Recorded(string id, object content) =>
        Copilot.Event("human_response.recorded", new { toolCallId = id, requestId = "r", actor = "human_response", response = new { responseKind = "ask_user", content } }, second++);

    async Task<SecureChannel> OpenAsync()
    {
        await client.Relay.WaitForPeerAsync(p => p.Id == host.Id, Patience);
        return await client.Hub.OpenAsync(host.Id);
    }

    static async Task<(string Outcome, string? Reason)> AnswerAsync(SecureChannel ch, object fields, string? request = null, string question = "q1")
    {
        var response = await ch.RequestAsync(Ops.SessionAnswer, new { id = Id, question, request = request ?? Guid.NewGuid().ToString(), fields });
        Assert.True(response.GetProperty("ok").GetBoolean(), response.GetRawText());
        var result = response.GetProperty("result");
        return (result.GetProperty("outcome").GetString()!, result.TryGetProperty("reason", out var r) ? r.GetString() : null);
    }

    static async Task<string[]> CapabilitiesAsync(SecureChannel ch)
    {
        var hello = await ch.RequestAsync(Ops.Hello, new { });
        return [.. hello.GetProperty("result").GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()!)];
    }

    [Fact]
    public async Task Hello_offers_answering_only_while_agent_ha_bridge_is_not_running_asked_afresh_each_time()
    {
        var ch = await OpenAsync();
        var offered = await CapabilitiesAsync(ch);
        Assert.Contains(Capabilities.SessionsAnswer, offered);
        Assert.Contains(Capabilities.SessionsApprove, offered);

        probe.Reason = "agent-ha-bridge is running for this user";
        Assert.Equal([Capabilities.SessionsRead], await CapabilitiesAsync(ch));

        probe.Reason = null;
        Assert.Contains(Capabilities.SessionsAnswer, await CapabilitiesAsync(ch));
    }

    // A phone shows the machine read-only and why, rather than only leaving the controls out.
    [Fact]
    public async Task While_agent_ha_bridge_runs_hello_says_why_the_machine_is_read_only_and_not_once_it_stops()
    {
        var ch = await OpenAsync();
        static JsonElement Machine(JsonElement hello) => hello.GetProperty("result").GetProperty("machine");
        Assert.False(Machine(await ch.RequestAsync(Ops.Hello, new { })).TryGetProperty("readOnly", out _));

        probe.Reason = "agent-ha-bridge is running for this user (AgentBridgeDaemon); answer at the machine or through it";
        Assert.Equal(probe.Reason, Machine(await ch.RequestAsync(Ops.Hello, new { })).GetProperty("readOnly").GetString());

        probe.Reason = null;
        Assert.False(Machine(await ch.RequestAsync(Ops.Hello, new { })).TryGetProperty("readOnly", out _));
    }

    [Fact]
    public async Task Hello_offers_approving_permission_prompts_only_on_a_host_with_remote_approval_on()
    {
        Serve(Answerer(remoteApproval: false));
        var ch = await OpenAsync();

        var offered = await CapabilitiesAsync(ch);
        Assert.Contains(Capabilities.SessionsAnswer, offered);
        Assert.DoesNotContain(Capabilities.SessionsApprove, offered);
    }

    [Fact]
    public async Task A_host_on_a_platform_without_delivery_never_offers_answering_and_refuses_an_answer_untyped()
    {
        Serve(new UnsupportedPlatformAnswerer());
        var ch = await OpenAsync();

        Assert.Equal([Capabilities.SessionsRead], await CapabilitiesAsync(ch));
        var (outcome, reason) = await AnswerAsync(ch, new { pick = "b" });
        Assert.Equal(("refused", true), (outcome, reason!.Contains("platform")));

        Serve(Answerer(platform: false));
        Assert.Equal("refused", (await AnswerAsync(ch, new { pick = "b" })).Outcome);
        Assert.Empty(injector.Plans);
    }

    [Fact]
    public async Task An_answer_the_transcript_then_records_is_delivered_after_typing_exactly_the_planned_keys()
    {
        injector.OnInject = () => Fixture.Append(events, Recorded("q1", new { pick = "b" }));
        var ch = await OpenAsync();

        var (outcome, reason) = await AnswerAsync(ch, new { pick = "b" });

        Assert.Equal(("delivered", (string?)null), (outcome, reason));
        var (pid, plan) = Assert.Single(injector.Plans);
        Assert.Equal(100, pid);
        Assert.Equal([(KeyPlan.Up + KeyPlan.Up + KeyPlan.Down, true)], plan.Sends.Select(s => (s.Text, s.Enter)));
    }

    [Fact]
    public async Task A_matching_answer_followed_at_once_by_the_call_failing_is_unconfirmed()
    {
        injector.OnInject = () =>
        {
            Fixture.Append(events, Recorded("q1", new { pick = "b" }));
            _ = Task.Delay(300).ContinueWith(_ => Fixture.Append(events, Copilot.ToolDone("q1", second++, success: false)), TaskScheduler.Default);
        };
        var ch = await OpenAsync();

        var (outcome, reason) = await AnswerAsync(ch, new { pick = "b" });

        Assert.Equal("unconfirmed", outcome);
        Assert.Contains("error", reason);
    }

    [Fact]
    public async Task A_different_recorded_answer_or_none_at_all_is_unconfirmed_never_delivered()
    {
        var ch = await OpenAsync();

        injector.OnInject = () => Fixture.Append(events, Recorded("q1", new { pick = "c" }));
        var (outcome, reason) = await AnswerAsync(ch, new { pick = "b" });
        Assert.Equal("unconfirmed", outcome);
        Assert.Contains("different answer", reason);

        // A fresh question, which the session never answers.
        Fixture.Append(events, Ask("q2", second++));
        await source.RefreshAsync();
        injector.OnInject = null;
        (outcome, reason) = await AnswerAsync(ch, new { pick = "a" }, question: "q2");
        Assert.Equal("unconfirmed", outcome);
        Assert.Contains("did not record an answer", reason);
        Assert.Equal(2, injector.Plans.Count);
    }

    [Fact]
    public async Task An_answer_to_a_question_no_longer_asked_is_stale_and_types_nothing()
    {
        var ch = await OpenAsync();

        Assert.Equal("stale", (await AnswerAsync(ch, new { pick = "b" }, question: "q0")).Outcome);

        // Answered at the machine a moment ago: the transcript says so before the host's own
        // view has caught up, and the transcript is what is checked just before typing.
        Fixture.Append(events, Recorded("q1", new { pick = "a" }));
        var (outcome, reason) = await AnswerAsync(ch, new { pick = "b" });
        Assert.Equal(("stale", "the question has already been answered"), (outcome, reason));
        Assert.Empty(injector.Plans);
    }

    // #173: the session's own question is the one listed while a delegate's permission prompt
    // also waits, and the CLI may be showing that dialog: keys typed for the form could approve
    // it. The transcript is read just before typing, as the host's view may be a pass behind.
    [Fact]
    public async Task An_answer_while_a_delegates_permission_prompt_also_waits_is_refused_and_types_nothing()
    {
        var ch = await OpenAsync();
        Fixture.Append(events, Copilot.ToolStart("c9", "powershell", new { command = "gh pr checks" }, second++, "helper"),
            Copilot.Permission("r1", "c9", Copilot.Prompts["commands"], second++));

        var (outcome, reason) = await AnswerAsync(ch, new { pick = "b" });

        Assert.Equal("refused", outcome);
        Assert.Contains("more than one prompt", reason);
        Assert.Empty(injector.Plans);
    }

    [Fact]
    public async Task A_second_answer_to_a_session_while_one_is_being_typed_is_busy()
    {
        var release = new TaskCompletionSource();
        injector.Gate = release.Task;
        injector.OnInject = () => Fixture.Append(events, Recorded("q1", new { pick = "b" }));
        var ch = await OpenAsync();

        var first = AnswerAsync(ch, new { pick = "b" });
        await Wait.UntilAsync(() => injector.Plans.Count == 1, "the first answer to start typing", Patience);
        var second = await AnswerAsync(ch, new { pick = "c" });
        release.SetResult();

        Assert.Equal("busy", second.Outcome);
        Assert.Equal("delivered", (await first).Outcome);
        Assert.Single(injector.Plans);
    }

    [Fact]
    public async Task An_answer_waiting_for_another_sessions_typing_checks_its_question_again_once_its_turn_comes()
    {
        const string Second = "77777777-7777-4777-8777-777777777777";
        var other = f.CopilotSession(Second, 200, name: "Second session");
        Fixture.Append(other, Copilot.User("go", 1), Ask("r1", 2));
        f.Processes.Run(AgentKind.Copilot, 200);
        await source.RefreshAsync();
        var release = new TaskCompletionSource();
        injector.Gate = release.Task;
        injector.OnInject = () => Fixture.Append(events, Recorded("q1", new { pick = "b" }));
        var ch = await OpenAsync();

        var first = AnswerAsync(ch, new { pick = "b" });
        await Wait.UntilAsync(() => injector.Plans.Count == 1, "the first answer to start typing", Patience);
        var waiting = ch.RequestAsync(Ops.SessionAnswer, new { id = Second, question = "r1", request = Guid.NewGuid().ToString(), fields = new { pick = "a" } });
        await Task.Delay(300);
        // Only one answer is typed at a time, and the second session's question is answered
        // at the machine while it waits.
        Assert.Single(injector.Plans);
        Fixture.Append(other, Recorded("r1", new { pick = "c" }));
        release.SetResult();

        Assert.Equal("delivered", (await first).Outcome);
        var result = (await waiting).GetProperty("result");
        Assert.Equal(("stale", "the question has already been answered"), (result.GetProperty("outcome").GetString(), result.GetProperty("reason").GetString()));
        Assert.Single(injector.Plans);
    }

    [Fact]
    public async Task Refused_stale_and_busy_outcomes_are_remembered_too_and_a_repeat_types_nothing()
    {
        var ch = await OpenAsync();

        // Refused while agent-ha-bridge runs; a repeat after it stops is still that outcome.
        probe.Reason = "agent-ha-bridge is running for this user";
        var refusedId = Guid.NewGuid().ToString();
        Assert.Equal("refused", (await AnswerAsync(ch, new { pick = "b" }, refusedId)).Outcome);
        probe.Reason = null;
        Assert.Equal(("refused", "agent-ha-bridge is running for this user"), await AnswerAsync(ch, new { pick = "b" }, refusedId));

        // Stale for a question not asked; the same request stays stale.
        var staleId = Guid.NewGuid().ToString();
        Assert.Equal("stale", (await AnswerAsync(ch, new { pick = "b" }, staleId, question: "q0")).Outcome);
        Assert.Equal("stale", (await AnswerAsync(ch, new { pick = "b" }, staleId, question: "q1")).Outcome);

        // Busy behind another answer; repeated once that one has finished, still busy.
        var release = new TaskCompletionSource();
        injector.Gate = release.Task;
        injector.OnInject = () => Fixture.Append(events, Recorded("q1", new { pick = "b" }));
        var first = AnswerAsync(ch, new { pick = "b" });
        await Wait.UntilAsync(() => injector.Plans.Count == 1, "the first answer to start typing", Patience);
        var busyId = Guid.NewGuid().ToString();
        Assert.Equal("busy", (await AnswerAsync(ch, new { pick = "c" }, busyId)).Outcome);
        release.SetResult();
        Assert.Equal("delivered", (await first).Outcome);
        Assert.Equal("busy", (await AnswerAsync(ch, new { pick = "c" }, busyId)).Outcome);

        Assert.Single(injector.Plans);
    }

    [Fact]
    public async Task A_repeated_request_returns_the_first_outcome_and_never_types_again()
    {
        var release = new TaskCompletionSource();
        injector.Gate = release.Task;
        injector.OnInject = () => Fixture.Append(events, Recorded("q1", new { pick = "b" }));
        var ch = await OpenAsync();
        var request = Guid.NewGuid().ToString();

        var first = AnswerAsync(ch, new { pick = "b" }, request);
        await Wait.UntilAsync(() => injector.Plans.Count == 1, "the answer to start typing", Patience);
        // Resent while the first is still being typed, then again on a new channel after.
        var during = AnswerAsync(ch, new { pick = "b" }, request);
        release.SetResult();
        var again = await AnswerAsync(await OpenAsync(), new { pick = "b" }, request);

        Assert.Equal("delivered", (await first).Outcome);
        Assert.Equal("delivered", (await during).Outcome);
        Assert.Equal("delivered", again.Outcome);
        Assert.Single(injector.Plans);
    }

    // ---- a form's words and their Enter (#467) ----

    const string Feedback = "Very close. The middle bar does not connect all the way";

    // The question the owner's answer went to, in small: an option list, then optional text.
    static string AskForm(string id, int s) => Copilot.ToolStart(id, "ask_user", new
    {
        message = "Approve the mark?",
        requestedSchema = new
        {
            properties = new { pick = new { type = "string", @enum = new[] { "a", "b", "c" } }, feedback = new { type = "string", title = "Feedback (optional)" } },
            required = new[] { "pick" },
        },
    }, s);

    // q1 answered and done, then the form asked as q2.
    async Task AskFormAsync()
    {
        Fixture.Append(events, Recorded("q1", new { pick = "a" }), Copilot.ToolDone("q1", second++), AskForm("q2", second++));
        await source.RefreshAsync();
    }

    static readonly object FormAnswer = new { pick = "b", feedback = Feedback };

    static async Task<JsonElement> AnswerResultAsync(SecureChannel ch, object fields, string request, string question = "q2")
    {
        var response = await ch.RequestAsync(Ops.SessionAnswer, new { id = Id, question, request, fields });
        Assert.True(response.GetProperty("ok").GetBoolean(), response.GetRawText());
        return response.GetProperty("result");
    }

    static string? Stage(JsonElement result) => result.TryGetProperty("stage", out var s) ? s.GetString() : null;

    // The CLI's screen: the option list, its caret moved once its keys have gone, until it takes
    // an Enter; then the text field, with the words once it has drawn them. Before is what else
    // the option list shows; hint, what else the text field does.
    static List<string> FormScreen(bool field, bool words, string? before = null, bool moved = false, string? hint = null)
    {
        if (field)
        {
            List<string> rows = ["Approve the mark?", "Feedback (optional)"];
            if (hint is not null) { rows.Add(hint); }
            return [.. rows, "╭──────────────╮", words ? $"│ {Feedback} │" : "│              │", "╰──────────────╯"];
        }
        List<string> list = ["Approve the mark?"];
        if (before is not null) { list.Add(before); }
        return [.. list, moved ? "    a" : "  ❯ a", moved ? "  ❯ b" : "    b", "    c"];
    }

    static bool HasEnterOnly(KeyPlan plan) => plan.Sends is [{ Text: "", Enter: true }];

    // The option list has taken its Enter, and the form moved to the text field.
    bool Picked() => injector.Plans.Any(p => p.Plan.Sends.Any(s => s.Enter));

    bool Moved() => injector.Plans.Count > 0;

    bool WordsTyped() => injector.Plans.Any(p => p.Plan.Sends.Any(s => s.Text == Feedback));

    // The Enter that submits the words: alone, after them.
    bool Submits(KeyPlan plan) => HasEnterOnly(plan) && WordsTyped();

    // A CLI that moves to the text field once the option is picked, and draws the words as soon
    // as they are typed.
    void DrawsWords() => injector.Screen = () => FormScreen(Picked(), WordsTyped(), moved: Moved());

    [Fact]
    public async Task A_forms_words_the_CLI_is_slow_to_draw_get_their_Enter_only_once_they_show_on_its_screen()
    {
        await AskFormAsync();
        var drawAt = DateTime.MaxValue;
        injector.Shows = Feedback;
        injector.Screen = () => FormScreen(Picked(), DateTime.UtcNow >= drawAt, moved: Moved());
        injector.OnInject = () =>
        {
            var plan = injector.Plans[^1].Plan;
            // A busy CLI takes the words in, and draws them, well after they were typed.
            if (plan.Sends.Any(s => s.Text == Feedback)) { drawAt = DateTime.UtcNow.AddMilliseconds(700); }
            if (Submits(plan)) { Fixture.Append(events, Recorded("q2", FormAnswer)); }
        };
        var ch = await OpenAsync();

        var result = await AnswerResultAsync(ch, FormAnswer, Guid.NewGuid().ToString());

        Assert.Equal("delivered", result.GetProperty("outcome").GetString());
        Assert.Equal(4, injector.Plans.Count);
        // The option list's keys, then its Enter alone, then the words with no Enter of their own.
        Assert.DoesNotContain(injector.Plans[0].Plan.Sends, s => s.Enter || s.Text == Feedback);
        Assert.True(HasEnterOnly(injector.Plans[1].Plan));
        Assert.Equal((Feedback, false), (Assert.Single(injector.Plans[2].Plan.Sends).Text, injector.Plans[2].Plan.Sends[0].Enter));
        // Their Enter alone, and only once the screen showed them.
        Assert.True(HasEnterOnly(injector.Plans[3].Plan));
        Assert.True(injector.At[3] >= injector.SeenAt, $"Enter at {injector.At[3]:O}, words seen at {injector.SeenAt:O}");
    }

    [Fact]
    public async Task Words_are_counted_on_the_field_they_go_to_not_on_the_screen_before_the_keys_that_open_it()
    {
        // The option list shows the same words (an earlier answer quoted in the question, say),
        // and the text field does not until they are typed. Counted before the option's keys,
        // they would seem to be there already, and typing them would not seem to add them.
        await AskFormAsync();
        injector.Screen = () => FormScreen(Picked(), WordsTyped(), before: $"  Last time: {Feedback}", moved: Moved());
        injector.OnInject = () => { if (Submits(injector.Plans[^1].Plan)) { Fixture.Append(events, Recorded("q2", FormAnswer)); } };
        var ch = await OpenAsync();

        var result = await AnswerResultAsync(ch, FormAnswer, Guid.NewGuid().ToString());

        Assert.Equal("delivered", result.GetProperty("outcome").GetString());
        Assert.True(HasEnterOnly(injector.Plans[^1].Plan));
    }

    [Fact]
    public async Task A_list_that_repaints_before_it_takes_its_Enter_is_not_taken_for_the_field_the_words_go_to()
    {
        // A busy CLI moves the caret at once, and takes the Enter that commits the option well
        // after. The text field it then shows has a hint reading like the words: counted while
        // the list was still up, the hint alone would pass for the words, and their Enter go
        // before they were drawn.
        await AskFormAsync();
        var fieldAt = DateTime.MaxValue;
        var drawAt = DateTime.MaxValue;
        injector.Shows = $"│ {Feedback} │";
        injector.Screen = () => FormScreen(DateTime.UtcNow >= fieldAt, DateTime.UtcNow >= drawAt, moved: Moved(), hint: $"e.g. {Feedback}");
        injector.OnInject = () =>
        {
            var plan = injector.Plans[^1].Plan;
            if (fieldAt == DateTime.MaxValue && plan.Sends.Any(s => s.Enter)) { fieldAt = DateTime.UtcNow.AddMilliseconds(300); }
            if (plan.Sends.Any(s => s.Text == Feedback)) { drawAt = DateTime.UtcNow.AddMilliseconds(400); }
            if (Submits(plan)) { Fixture.Append(events, Recorded("q2", FormAnswer)); }
        };
        var ch = await OpenAsync();

        var result = await AnswerResultAsync(ch, FormAnswer, Guid.NewGuid().ToString());

        Assert.Equal("delivered", result.GetProperty("outcome").GetString());
        Assert.True(HasEnterOnly(injector.Plans[^1].Plan));
        Assert.True(injector.At[^1] >= injector.SeenAt, $"Enter at {injector.At[^1]:O}, words seen at {injector.SeenAt:O}");
    }

    [Fact]
    public async Task Words_are_not_typed_when_the_field_they_go_to_never_shows()
    {
        // The option's keys and its Enter went, and the screen never moved on: whatever it is
        // showing, the words are not for it.
        await AskFormAsync();
        injector.Screen = () => FormScreen(field: false, words: false);
        var ch = await OpenAsync();

        var result = await AnswerResultAsync(ch, FormAnswer, Guid.NewGuid().ToString());

        Assert.Equal(("unconfirmed", "inserted"), (result.GetProperty("outcome").GetString(), Stage(result)));
        Assert.Contains("did not show", result.GetProperty("reason").GetString());
        Assert.Equal(2, injector.Plans.Count);
        Assert.DoesNotContain(injector.Plans, p => p.Plan.Sends.Any(s => s.Text == Feedback));
    }

    [Fact]
    public async Task Words_the_screen_could_never_show_are_refused_before_anything_is_typed()
    {
        // Only line drawing: nothing of it is looked for on screen, so its Enter could never go.
        await AskFormAsync();
        DrawsWords();
        var ch = await OpenAsync();

        var (outcome, reason) = await AnswerAsync(ch, new { pick = "b", feedback = "────" }, question: "q2");

        Assert.Equal("refused", outcome);
        Assert.Contains("line-drawing", reason);
        Assert.Empty(injector.Plans);
    }

    [Fact]
    public async Task An_answer_typed_into_the_prompt_that_the_session_never_records_is_inserted_not_delivered_with_one_Enter_and_no_more()
    {
        // The words show, their Enter goes, and the CLI keeps the form on screen: it took the
        // Enter as a new line, as the owner's did.
        await AskFormAsync();
        DrawsWords();
        var ch = await OpenAsync();

        var result = await AnswerResultAsync(ch, FormAnswer, Guid.NewGuid().ToString());

        Assert.Equal(("unconfirmed", "inserted"), (result.GetProperty("outcome").GetString(), Stage(result)));
        Assert.Contains("may not have been submitted", result.GetProperty("reason").GetString());
        Assert.Equal(4, injector.Plans.Count);
        Assert.Equal(2, injector.Plans.Sum(p => p.Plan.Sends.Count(s => s.Enter)));
    }

    [Fact]
    public async Task Words_that_never_show_on_the_screen_are_left_unsubmitted_with_nothing_after_them_pressed()
    {
        // The CLI never draws the words: whatever state it is in, an Enter now could go anywhere.
        await AskFormAsync();
        injector.Screen = () => FormScreen(Picked(), words: false, moved: Moved());
        var ch = await OpenAsync();

        var result = await AnswerResultAsync(ch, FormAnswer, Guid.NewGuid().ToString());

        Assert.Equal(("unconfirmed", "inserted"), (result.GetProperty("outcome").GetString(), Stage(result)));
        Assert.Contains("not submitted", result.GetProperty("reason").GetString());
        Assert.Contains("finish it at the machine", result.GetProperty("reason").GetString());
        // The option list's keys, its Enter and the words went; no Enter after the words, ever.
        Assert.Equal(3, injector.Plans.Count);
        Assert.Equal((Feedback, false), (injector.Plans[^1].Plan.Sends[^1].Text, injector.Plans[^1].Plan.Sends[^1].Enter));
        Assert.Equal(1, injector.Plans.Sum(p => p.Plan.Sends.Count(s => s.Enter)));
    }

    [Fact]
    public async Task An_answer_given_at_the_machine_while_the_words_wait_to_show_gets_no_Enter_from_the_host()
    {
        // The person answers at the terminal in the moment the host waits for the words: the
        // Enter it was about to press would go to whatever the session shows next.
        await AskFormAsync();
        DrawsWords();
        injector.OnInject = () =>
        {
            if (injector.Plans[^1].Plan.Sends.Any(s => s.Text == Feedback))
            {
                Fixture.Append(events, Recorded("q2", new { pick = "c" }), Copilot.ToolDone("q2", second++));
            }
        };
        var ch = await OpenAsync();

        var result = await AnswerResultAsync(ch, FormAnswer, Guid.NewGuid().ToString());

        Assert.Equal(("unconfirmed", "committed"), (result.GetProperty("outcome").GetString(), Stage(result)));
        // Nothing after the words.
        Assert.Contains(injector.Plans[^1].Plan.Sends, s => s.Text == Feedback);
    }

    [Fact]
    public async Task An_answer_with_words_is_not_typed_at_all_into_a_screen_the_host_cannot_read()
    {
        await AskFormAsync();
        var ch = await OpenAsync();

        var (outcome, reason) = await AnswerAsync(ch, FormAnswer, question: "q2");

        Assert.Equal("refused", outcome);
        Assert.Contains("could not read the session's screen", reason);
        Assert.Empty(injector.Plans);
        // Nothing typed, so the prompt may still be answered once the screen can be read.
        DrawsWords();
        injector.OnInject = () => { if (Submits(injector.Plans[^1].Plan)) { Fixture.Append(events, Recorded("q2", FormAnswer)); } };
        Assert.Equal("delivered", (await AnswerAsync(ch, FormAnswer, question: "q2")).Outcome);
    }

    [Fact]
    public async Task An_answer_recorded_after_the_timeout_comes_back_delivered_to_a_resend_after_a_reconnect_without_typing_again()
    {
        await AskFormAsync();
        DrawsWords();
        var ch = await OpenAsync();
        var request = Guid.NewGuid().ToString();

        var first = await AnswerResultAsync(ch, FormAnswer, request);
        Assert.Equal(("unconfirmed", "inserted"), (first.GetProperty("outcome").GetString(), Stage(first)));
        var typed = injector.Plans.Count;
        // Not yet recorded: the same answer again.
        Assert.Equal("unconfirmed", (await AnswerResultAsync(ch, FormAnswer, request)).GetProperty("outcome").GetString());

        // Submitted at the machine after the host stopped watching, its Enter a new line in the
        // words, as the owner's was.
        Fixture.Append(events, Recorded("q2", new { pick = "b", feedback = Feedback + "\n" }), Copilot.ToolDone("q2", second++));
        var again = await AnswerResultAsync(await OpenAsync(), FormAnswer, request);

        Assert.Equal("delivered", again.GetProperty("outcome").GetString());
        Assert.Null(Stage(again));
        Assert.Equal(typed, injector.Plans.Count);
    }

    [Fact]
    public async Task An_answer_whose_typing_was_interrupted_comes_back_delivered_once_the_session_records_it()
    {
        // The injector failed while typing the words: some of them may have landed.
        await AskFormAsync();
        DrawsWords();
        injector.OnInject = () =>
        {
            if (injector.Plans[^1].Plan.Sends.Any(s => s.Text == Feedback)) { injector.Result = new(InjectionStatus.Interrupted, "the console went away"); }
        };
        var ch = await OpenAsync();
        var request = Guid.NewGuid().ToString();

        var first = await AnswerResultAsync(ch, FormAnswer, request);
        Assert.Equal(("unconfirmed", "inserted"), (first.GetProperty("outcome").GetString(), Stage(first)));
        var typed = injector.Plans.Count;

        Fixture.Append(events, Recorded("q2", FormAnswer), Copilot.ToolDone("q2", second++));
        var again = await AnswerResultAsync(await OpenAsync(), FormAnswer, request);

        Assert.Equal("delivered", again.GetProperty("outcome").GetString());
        Assert.Equal(typed, injector.Plans.Count);
    }

    [Fact]
    public async Task A_late_record_whose_completion_never_follows_settles_on_the_one_resend_a_reconnect_makes()
    {
        await AskFormAsync();
        DrawsWords();
        var ch = await OpenAsync();
        var request = Guid.NewGuid().ToString();
        Assert.Equal("inserted", Stage(await AnswerResultAsync(ch, FormAnswer, request)));

        // Recorded at the machine, and the call's completion never written. A client asks once
        // per reconnect: the moment allowed for a completion that might say the call failed is
        // waited out within that one ask.
        Fixture.Append(events, Recorded("q2", FormAnswer));
        var again = await AnswerResultAsync(await OpenAsync(), FormAnswer, request);

        Assert.Equal("delivered", again.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task A_late_record_of_another_answer_is_committed_and_a_resend_never_answers_a_newer_question()
    {
        await AskFormAsync();
        DrawsWords();
        var ch = await OpenAsync();
        var request = Guid.NewGuid().ToString();

        Assert.Equal("inserted", Stage(await AnswerResultAsync(ch, FormAnswer, request)));
        var typed = injector.Plans.Count;
        // Answered differently at the machine, then the session asks something new.
        Fixture.Append(events, Recorded("q2", new { pick = "c" }), Copilot.ToolDone("q2", second++), Ask("q3", second++));
        await source.RefreshAsync();

        var again = await AnswerResultAsync(await OpenAsync(), FormAnswer, request);

        Assert.Equal(("unconfirmed", "committed"), (again.GetProperty("outcome").GetString(), Stage(again)));
        Assert.Contains("different answer", again.GetProperty("reason").GetString());
        Assert.Equal(typed, injector.Plans.Count);
    }

    [Fact]
    public async Task While_agent_ha_bridge_runs_an_answer_is_refused_with_its_reason_and_nothing_is_typed()
    {
        probe.Reason = "agent-ha-bridge is running for this user (AgentBridgeDaemon_x)";
        var ch = await OpenAsync();

        var (outcome, reason) = await AnswerAsync(ch, new { pick = "b" });

        Assert.Equal(("refused", probe.Reason), (outcome, reason));
        Assert.Empty(injector.Plans);
    }

    [Fact]
    public async Task Agent_ha_bridge_starting_after_the_request_arrived_still_stops_the_typing()
    {
        // Clear when the request arrives, running by the time the keys would go.
        probe.Answers = new Queue<string?>([null, "agent-ha-bridge is running for this user"]);
        var ch = await OpenAsync();

        var (outcome, reason) = await AnswerAsync(ch, new { pick = "b" });

        Assert.Equal(("refused", "agent-ha-bridge is running for this user"), (outcome, reason));
        Assert.Empty(injector.Plans);
    }

    [Fact]
    public async Task An_invalid_answer_or_a_request_without_a_uuid_is_refused_untyped()
    {
        var ch = await OpenAsync();

        Assert.Equal(("refused", "\"pick\": not one of the choices"), await AnswerAsync(ch, new { pick = "z" }));
        Assert.Equal(("refused", "request must be a UUID"), await AnswerAsync(ch, new { pick = "b" }, request: "7"));
        Assert.Empty(injector.Plans);
    }

    [Fact]
    public async Task Keys_that_may_have_landed_before_the_injector_failed_are_unconfirmed_and_nothing_typed_is_refused()
    {
        var ch = await OpenAsync();

        injector.Result = new InjectionResult(InjectionStatus.Interrupted, "the session's console closed while the answer was being typed");
        var (outcome, reason) = await AnswerAsync(ch, new { pick = "b" });
        Assert.Equal("unconfirmed", outcome);
        Assert.Contains("console closed", reason);

        // A different question, so the first attempt's outcome is not what comes back.
        Fixture.Append(events, Ask("q2", second++));
        await source.RefreshAsync();
        injector.Result = new InjectionResult(InjectionStatus.NothingTyped, "the session runs as administrator");
        Assert.Equal(("refused", "the session runs as administrator"), await AnswerAsync(ch, new { pick = "b" }, question: "q2"));
    }

    sealed class FakeProbe : IAgentHaBridgeProbe
    {
        public string? Reason;
        public Queue<string?>? Answers;

        public string? Active() => Answers is { Count: > 0 } queue ? queue.Dequeue() : Reason;
    }

    sealed class NoGuard : ITargetGuard
    {
        public string? Refuse(int processId) => null;
    }

    sealed class FakeInjector : IConsoleInjector
    {
        public readonly List<(int Pid, KeyPlan Plan)> Plans = [];
        public Action? OnInject;
        public Task Gate = Task.CompletedTask;
        public InjectionResult Result = new(InjectionStatus.Typed, "ok");
        // The session's screen as the CLI draws it, or null for a host that cannot read it.
        public Func<IReadOnlyList<string>?> Screen = () => null;
        // When each plan went, and when the screen was first seen showing what Shows names.
        public readonly List<DateTime> At = [];
        public string? Shows;
        public DateTime? SeenAt;

        public async Task<InjectionResult> InjectAsync(int processId, KeyPlan plan, CancellationToken cancellationToken = default)
        {
            lock (Plans) { Plans.Add((processId, plan)); At.Add(DateTime.UtcNow); }
            await Gate;
            if (Result.Status == InjectionStatus.Typed) { OnInject?.Invoke(); }
            return Result;
        }

        public Task<ConsoleScreen> ReadScreenAsync(int processId, CancellationToken cancellationToken = default)
        {
            var rows = Screen();
            if (rows is not null && Shows is not null && SeenAt is null && string.Concat(rows).Contains(Shows, StringComparison.Ordinal)) { SeenAt = DateTime.UtcNow; }
            return Task.FromResult(new ConsoleScreen(rows, rows is null ? "this host cannot read the session's screen" : null));
        }
    }
}
