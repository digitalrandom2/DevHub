// Asks the real free AI on this PC to build the three trial apps from the spec, and reports the truth.
// It writes only inside the folder given as the first argument.
using System.Diagnostics;
using System.Text;
using DevHub.Core;

Console.OutputEncoding = Encoding.UTF8;
var codex = args.Contains("--codex");
var claude = args.Contains("--claude");
var magnitude = args.Contains("--magnitude");
args = args.Where(a => a is not ("--codex" or "--claude" or "--magnitude")).ToArray();
if (args is not [var output, ..] || Directory.Exists(output))
{
    Console.WriteLine("Usage: dotnet run --project tools/DevHub.Trial -- <new folder> [part of an app name] [--codex] [--claude] [--magnitude]");
    Console.WriteLine("--codex lets Codex review and fix each app, using your ChatGPT plan.");
    Console.WriteLine("--claude lets Claude lead, using your Claude plan. With --codex it can also give jobs to Codex, and with --magnitude to Magnitude.");
    return 2;
}

// Kept tiny on purpose: they test the AI on each kind of job, nobody will use them.
// The last one is a normal size, to find where the free AI stops being good enough.
(string Name, string Idea)[] apps =
[
    ("stock-list", "Keep a list of goods in my shop with how many I have. I can add goods and take goods away. Nothing else."),
    ("coffee-orders", "កម្មវិធីគិតលុយកាហ្វេ។ ខ្ញុំបញ្ចូលចំនួនកែវ ហើយកម្មវិធីបង្ហាញតម្លៃសរុប។ មួយកែវ ៥០០០ រៀល។ មិនត្រូវការអ្វីផ្សេងទៀតទេ។"),
    ("daily-sales", "Write down the amount of each sale. Show the total for today. Nothing else."),
    ("full-size", "Keep a list of goods in my shop with how many I have. I add goods I buy and take away goods I sell. Show me what is running low."),
];

using var ai = new LocalAiEngine();
var tools = new AppToolchain();
var jobs = new Jobs();
var team = AiTeam.Of(Agents.Magnitude, ai, codex ? new CodexEngine() : null);
if (claude)
{
    var helpers = new List<Worker>();
    if (codex) helpers.Add(new(Agents.Codex, new CodexEngine()));
    if (magnitude) try { await ai.FindModelAsync(default); helpers.Add(new(Agents.Magnitude, ai)); }
    catch (DevHubException e) { Console.WriteLine($"Without Magnitude: {e.Message}"); }
    team = new AiTeam(new(Agents.Claude, new ClaudeEngine()), helpers);
}
else
{
    Console.WriteLine($"Model: {await ai.FindModelAsync(default)}");
}
var builder = new AppBuilder(team, tools) { Jobs = jobs };
Directory.CreateDirectory(output);
var passed = 0;
var chosen = apps.Where(a => args.Length < 2 || a.Name.Contains(args[1])).ToList();
foreach (var (name, idea) in chosen)
{
    var watch = Stopwatch.StartNew();
    var draft = Directory.CreateDirectory(Path.Combine(output, name)).FullName;
    Console.WriteLine($"\n== {name}");
    try
    {
        var plan = await builder.PlanAsync(idea, null, default);
        Console.WriteLine($"Plan: {plan.Name} - {plan.Summary}");
        foreach (var promise in plan.Promises) Console.WriteLine($"  * {promise}");
        if (plan.Team is not null) Console.WriteLine($"Team: {string.Join(", ", plan.Team.Select(t => $"{t.Key}: {t.Value}"))}");
        AppBuilder.Prepare(draft, idea, plan);
        var report = await builder.BuildAsync(draft, new Steps(), default);
        passed++;
        Console.WriteLine($"PASSED in {watch.Elapsed:mm\\:ss}, {report.Repairs} repairs, {report.Checks.Count} checks");
        if (report.Review is not null) Console.WriteLine(report.Review);
    }
    catch (DevHubException e)
    {
        Console.WriteLine($"FAILED after {watch.Elapsed:mm\\:ss}: {e.Message} {e.NextStep}");
    }
}
Console.WriteLine("\n== How well the AI did each kind of job");
foreach (var job in jobs.All.GroupBy(j => j.Job))
{
    Console.WriteLine($"{job.Key}: finished {job.Count(j => j.Passed)} of {job.Count()}, right first time {job.Count(j => j.Passed && j.Problems.Count == 0)}, "
        + $"{job.Sum(j => j.Problems.Count)} wrong answers, {job.Average(j => j.Time.TotalSeconds):0} seconds on average");
}
Console.WriteLine($"\n{passed} of {chosen.Count} apps passed. Files are in {Path.GetFullPath(output)}");
return passed == chosen.Count ? 0 : 1;

internal sealed class Jobs : IProgress<JobResult>
{
    public List<JobResult> All { get; } = [];

    public void Report(JobResult value)
    {
        All.Add(value);
        Console.WriteLine($"  [{value.Job}] {(value.Passed ? "done" : "GAVE UP")} in {value.Time.TotalSeconds:0} s");
        foreach (var problem in value.Problems) Console.WriteLine($"    wrong answer: {problem.ReplaceLineEndings("\n      ")}");
    }
}

internal sealed class Steps : IProgress<string>
{
    public void Report(string value) => Console.WriteLine($"  {DateTime.Now:HH:mm:ss} {value}");
}
