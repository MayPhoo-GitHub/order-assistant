// Runs real questions through the real agent (Claude + tools + sample data) and checks that it
// called the right tools and that the answer contains the facts that matter.
//
//   dotnet run --project evals/OrderAssistant.Evals            # all cases
//   dotnet run --project evals/OrderAssistant.Evals -- recon   # only cases whose id contains "recon"
//
// Costs real API tokens (a full run on Claude Haiku 5.5 is a fraction of a cent).

using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrderAssistant.Api.Ai;
using OrderAssistant.Api.Data;
using OrderAssistant.Api.Reconciliation;
using OrderAssistant.Api.Tools;

var config = new ConfigurationBuilder()
    .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: true)
    .AddUserSecrets("order-assistant-7f3c1a")
    .AddEnvironmentVariables()
    .Build();

var options = new ClaudeOptions();
config.GetSection("Claude").Bind(options);
if (Environment.GetEnvironmentVariable("EVAL_MODEL") is { Length: > 0 } model) options.Model = model;

var filter = args.FirstOrDefault();
var cases = JsonSerializer.Deserialize<List<EvalCase>>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "cases.json")),
        new JsonSerializerOptions(JsonSerializerDefaults.Web))!
    .Where(c => filter is null || c.Id.Contains(filter, StringComparison.OrdinalIgnoreCase))
    .ToList();

var clock = TimeProvider.System;
var store = new InMemoryOrderStore(clock);
var chatModel = new ClaudeChatModel(Options.Create(options));
var assistant = new AssistantService(chatModel, new OrderTools(store, new Reconciler(store), clock), clock,
    Options.Create(options), NullLogger<AssistantService>.Instance);

Console.WriteLine($"Running {cases.Count} eval cases on {options.Model} (effort: {options.Effort ?? "default"})\n");

var results = new List<EvalResult>();
foreach (var c in cases)
{
    var history = (c.History ?? [])
        .Select(t => t.Role == "user" ? ChatMessage.User(t.Text) : ChatMessage.Assistant(t.Text))
        .Append(ChatMessage.User(c.Question))
        .ToList();

    AssistantAnswer answer;
    try
    {
        answer = await assistant.AskAsync(history);
    }
    catch (ModelNotConfiguredException ex)
    {
        Console.Error.WriteLine(ex.Message);
        return 2;
    }

    var failures = Grade(c, answer);
    results.Add(new EvalResult(c.Id, failures.Count == 0, failures, answer));

    Console.ForegroundColor = failures.Count == 0 ? ConsoleColor.Green : ConsoleColor.Red;
    Console.Write(failures.Count == 0 ? "PASS " : "FAIL ");
    Console.ResetColor();
    Console.WriteLine($"{c.Id,-24} {string.Join(", ", answer.ToolCalls.Select(t => t.Name)),-45} {answer.ElapsedMs,6} ms  ${answer.EstimatedCostUsd:0.00000}");
    foreach (var f in failures) Console.WriteLine($"     - {f}");
    if (failures.Count > 0) Console.WriteLine($"     answer: {answer.Reply.ReplaceLineEndings(" ")}");
}

var passed = results.Count(r => r.Passed);
var totalCost = results.Sum(r => r.Answer.EstimatedCostUsd);
var meanMs = results.Count == 0 ? 0 : results.Average(r => r.Answer.ElapsedMs);
Console.WriteLine($"\n{passed}/{results.Count} passed ({(results.Count == 0 ? 0 : 100.0 * passed / results.Count):0}%), " +
                  $"mean latency {meanMs / 1000:0.0}s, total cost ${totalCost:0.0000}");

var reportPath = Path.Combine(Directory.GetCurrentDirectory(), "eval-report.json");
File.WriteAllText(reportPath, JsonSerializer.Serialize(new
{
    model = options.Model,
    effort = options.Effort,
    ranAt = DateTimeOffset.UtcNow,
    passed,
    total = results.Count,
    totalCostUsd = totalCost,
    results = results.Select(r => new
    {
        r.Id,
        r.Passed,
        r.Failures,
        reply = r.Answer.Reply,
        tools = r.Answer.ToolCalls.Select(t => new { t.Name, t.Input }),
        r.Answer.ElapsedMs,
        r.Answer.Usage,
    }),
}, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
Console.WriteLine($"Report: {reportPath}");

return passed == results.Count ? 0 : 1;

static List<string> Grade(EvalCase c, AssistantAnswer answer)
{
    var failures = new List<string>();
    var called = answer.ToolCalls.Select(t => t.Name).ToHashSet();
    var reply = answer.Reply;

    foreach (var tool in c.ExpectTools ?? [])
        if (!called.Contains(tool)) failures.Add($"expected a call to {tool}");

    if (c.ExpectToolsAnyOf is { Count: > 0 } anyOf && !anyOf.Any(called.Contains))
        failures.Add($"expected a call to one of {string.Join(", ", anyOf)}");

    if (c.ExpectNoTools && called.Count > 0)
        failures.Add($"expected no tool calls, got {string.Join(", ", called)}");

    foreach (var group in c.MustMention ?? [])
        if (!group.Any(term => reply.Contains(term, StringComparison.OrdinalIgnoreCase)))
            failures.Add($"answer should mention {string.Join(" or ", group.Select(t => $"\"{t}\""))}");

    foreach (var term in c.MustNotMention ?? [])
        if (reply.Contains(term, StringComparison.OrdinalIgnoreCase))
            failures.Add($"answer should not mention \"{term}\"");

    return failures;
}

internal sealed record Turn(string Role, string Text);

internal sealed record EvalCase(
    string Id,
    string Question,
    List<Turn>? History,
    List<string>? ExpectTools,
    List<string>? ExpectToolsAnyOf,
    bool ExpectNoTools,
    List<List<string>>? MustMention,
    List<string>? MustNotMention);

internal sealed record EvalResult(string Id, bool Passed, List<string> Failures, AssistantAnswer Answer);
