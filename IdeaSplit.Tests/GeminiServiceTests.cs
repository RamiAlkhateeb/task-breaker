using IdeaSplit.Shared.Services;
using Microsoft.JSInterop;
using Nxt.UI;
using Nxt.UI.Ai;

namespace IdeaSplit.Tests;

public class GeminiServiceTests
{
    private static readonly DateTime Today = new(2026, 11, 26);

    // ClampDate ----------------------------------------------------------------------------------

    [Fact]
    public void ClampDate_keeps_dates_inside_the_plan_window()
    {
        Assert.Equal(Today, GeminiService.ClampDate(Today, Today));
        Assert.Equal(Today.AddDays(5), GeminiService.ClampDate(Today.AddDays(5), Today));
        Assert.Equal(Today.AddDays(30), GeminiService.ClampDate(Today.AddDays(30), Today));
    }

    [Fact]
    public void ClampDate_moves_past_dates_to_today_and_far_dates_to_the_last_plan_day()
    {
        Assert.Equal(Today, GeminiService.ClampDate(Today.AddDays(-3), Today));
        Assert.Equal(Today.AddDays(30), GeminiService.ClampDate(Today.AddDays(31), Today));
        Assert.Equal(Today.AddDays(30), GeminiService.ClampDate(Today.AddYears(1), Today));
    }

    // SplitEvenly --------------------------------------------------------------------------------

    private static List<string> Tasks(int count) => Enumerable.Range(1, count).Select(index => $"t{index}").ToList();

    private static int[] Counts(List<List<string>> days) => days.Select(day => day.Count).ToArray();

    [Theory]
    [InlineData(7, 5)]
    [InlineData(10, 7)]
    [InlineData(11, 3)]
    [InlineData(5, 5)]
    [InlineData(31, 30)]
    public void SplitEvenly_fills_every_day_when_there_are_enough_tasks(int taskCount, int dayCount)
    {
        var days = GeminiService.SplitEvenly(Tasks(taskCount), dayCount);

        Assert.Equal(dayCount, days.Count);
        Assert.All(days, day => Assert.NotEmpty(day));
        Assert.True(Counts(days).Max() - Counts(days).Min() <= 1);
        Assert.Equal(Tasks(taskCount), days.SelectMany(day => day));
    }

    [Fact]
    public void SplitEvenly_no_longer_leaves_the_last_day_empty()
    {
        // The old ceiling split gave 2, 2, 2, 1, 0: nothing on the deadline day.
        var days = GeminiService.SplitEvenly(Tasks(7), 5);
        Assert.NotEmpty(days[^1]);
        Assert.Equal(new[] { 2, 1, 2, 1, 1 }, Counts(days));
    }

    [Fact]
    public void SplitEvenly_spaces_out_fewer_tasks_than_days_up_to_the_last_day()
    {
        var days = GeminiService.SplitEvenly(Tasks(3), 5);
        Assert.Equal(new[] { 1, 0, 1, 0, 1 }, Counts(days));
        Assert.Equal(Tasks(3), days.SelectMany(day => day));

        Assert.Equal(new[] { 1, 0, 0, 0, 0, 0, 1 }, Counts(GeminiService.SplitEvenly(Tasks(2), 7)));
    }

    [Fact]
    public void SplitEvenly_handles_edge_cases()
    {
        Assert.Equal(new[] { 1, 0, 0 }, Counts(GeminiService.SplitEvenly(Tasks(1), 3)));
        Assert.Equal(new[] { 0, 0, 0 }, Counts(GeminiService.SplitEvenly([], 3)));
        Assert.Equal(new[] { 4 }, Counts(GeminiService.SplitEvenly(Tasks(4), 1)));
        Assert.Empty(GeminiService.SplitEvenly(Tasks(4), 0));
    }

    // Response parsing (through the shared client's no-key fallback, so the JSON is deserialised for real) --------

    [Fact]
    public async Task PlanDays_uses_the_days_as_given_when_the_count_matches()
    {
        var service = ServiceAnswering("""{"days":[{"tasks":["a"," "]},{"tasks":[]},{"tasks":["b","c"]}]}""");
        var days = await service.PlanDaysAsync("idea", 3);
        Assert.Equal(new[] { new[] { "a" }, Array.Empty<string>(), new[] { "b", "c" } }, days.Select(day => day.ToArray()));
    }

    [Fact]
    public async Task PlanDays_respreads_the_tasks_when_the_model_returns_the_wrong_number_of_days()
    {
        var service = ServiceAnswering("""{"days":[{"tasks":["a","b","c"]},{"tasks":["d","e","f","g"]}]}""");
        var days = await service.PlanDaysAsync("idea", 5);
        Assert.Equal(5, days.Count);
        Assert.All(days, day => Assert.NotEmpty(day));
        Assert.Equal(new[] { "a", "b", "c", "d", "e", "f", "g" }, days.SelectMany(day => day));
    }

    [Fact]
    public async Task PlanDays_rejects_an_empty_plan()
    {
        var service = ServiceAnswering("""{"days":[{"tasks":[" "]},{"tasks":[]}]}""");
        await Assert.ThrowsAsync<AiFallbackException>(() => service.PlanDaysAsync("idea", 2));
    }

    [Fact]
    public async Task BreakDown_and_title_read_their_fields()
    {
        Assert.Equal(new[] { "x", "y" }, (await ServiceAnswering("""{"tasks":["x","y"]}""").BreakDownIdeaAsync("idea")).Tasks);
        Assert.Equal("Party Plan", await ServiceAnswering("""{"title":"  Party Plan "}""").GenerateTitleAsync("idea"));
        await Assert.ThrowsAsync<AiFallbackException>(() => ServiceAnswering("""{"tasks":[]}""").BreakDownIdeaAsync("idea"));
        await Assert.ThrowsAsync<AiFallbackException>(() => ServiceAnswering("""{"title":""}""").GenerateTitleAsync("idea"));
        await Assert.ThrowsAsync<AiFallbackException>(() => ServiceAnswering("not json").GenerateTitleAsync("idea"));
    }

    [Fact]
    public async Task Converse_reads_tasks_clamps_dates_and_sorts_them()
    {
        var today = DateTime.Today;
        var json = $$"""
            {"reply":" Shall I add these? ","action":"Propose","tasks":[
              {"title":" Later ","date":"{{today.AddDays(2):yyyy-MM-dd}}","project":" Trip "},
              {"title":"Past","date":"{{today.AddDays(-4):yyyy-MM-dd}}"},
              {"title":"Far","date":"{{today.AddDays(90):yyyy-MM-dd}}","project":" "},
              {"title":"No date","date":"someday"},
              {"title":"  ","date":"{{today:yyyy-MM-dd}}"}
            ]}
            """;
        var result = await ServiceAnswering(json).ConverseAsync([new AssistantTurn(true, "Plan my week")], "");

        Assert.Equal("Shall I add these?", result.Reply);
        Assert.Equal(AssistantAction.Propose, result.Action);
        Assert.Equal(4, result.Tasks.Count);
        Assert.Equal(result.Tasks.OrderBy(task => task.Date).Select(task => task.Title), result.Tasks.Select(task => task.Title));
        Assert.Equal(new SuggestedTask("Later", today.AddDays(2), "Trip"), result.Tasks.Single(task => task.Title == "Later"));
        Assert.Equal(today, result.Tasks.Single(task => task.Title == "Past").Date);
        Assert.Equal(today, result.Tasks.Single(task => task.Title == "No date").Date);
        var far = result.Tasks.Single(task => task.Title == "Far");
        Assert.Equal(today.AddDays(30), far.Date);
        Assert.Null(far.ProjectName);
    }

    [Theory]
    [InlineData("add", true, AssistantAction.Add)]
    [InlineData("propose", true, AssistantAction.Propose)]
    [InlineData("propose", false, AssistantAction.Discuss)]
    [InlineData("discuss", true, AssistantAction.Discuss)]
    [InlineData("something else", false, AssistantAction.Discuss)]
    public async Task Converse_maps_the_action(string action, bool withTask, AssistantAction expected)
    {
        var tasks = withTask ? $$"""[{"title":"Gym","date":"{{DateTime.Today:yyyy-MM-dd}}"}]""" : "[]";
        var service = ServiceAnswering($$"""{"reply":"ok","action":"{{action}}","tasks":{{tasks}}}""");
        Assert.Equal(expected, (await service.ConverseAsync([new AssistantTurn(true, "hi")], "")).Action);
    }

    [Fact]
    public async Task Converse_rejects_an_empty_reply_that_proposes_nothing()
    {
        var service = ServiceAnswering("""{"reply":" ","action":"discuss","tasks":[]}""");
        await Assert.ThrowsAsync<AiFallbackException>(() => service.ConverseAsync([new AssistantTurn(true, "hi")], ""));
    }

    // Helpers ------------------------------------------------------------------------------------

    /// <summary>A GeminiService with no Gemini key, so every request goes to a fallback that answers <paramref name="json"/>.</summary>
    private static GeminiService ServiceAnswering(string json)
    {
        var settings = new AiSettingsService(new LocalStore(new EmptyLocalStorage(), new NxtOptions()));
        return new GeminiService(new GeminiClient(new HttpClient(), settings, [new FixedAnswer(json)]));
    }

    private sealed class FixedAnswer(string json) : IAiFallback
    {
        public string Name => "Test";
        public bool IsAvailable => true;
        public Task<string> GenerateJsonAsync(string prompt, object schema) => Task.FromResult(json);
    }

    /// <summary>Browser localStorage with nothing in it (no Gemini key saved).</summary>
    private sealed class EmptyLocalStorage : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult<TValue>(default!);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            ValueTask.FromResult<TValue>(default!);
    }
}
