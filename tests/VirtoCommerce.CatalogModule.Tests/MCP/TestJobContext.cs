using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VirtoCommerce.MCP.Core;
using VirtoCommerce.MCP.Core.Services;
using VirtoCommerce.Platform.Core.Jobs;

namespace VirtoCommerce.CatalogModule.Tests.MCP;

// The context a job's handler gets from the MCP module: progress and the result, recorded; the result as get_job_status
// returns it, written as tool answers are.
public class TestJobContext : IJobExecutionContext, IJobProgress, IMcpJobResultContext
{
    public List<JobProgressInfo> Reports { get; } = [];

    // The result recorded when each progress was reported: the MCP module saves it with the progress.
    public List<JsonElement> ResultsAtReports { get; } = [];

    public JsonElement Result { get; private set; }

    public string JobId => "engine-1";

    public IJobProgress Progress => this;

    public IReadOnlyDictionary<string, string> Headers { get; } = new Dictionary<string, string>();

    public Task Report(JobProgressInfo progress, CancellationToken cancellationToken = default)
    {
        Reports.Add(progress);
        ResultsAtReports.Add(Result);
        return Task.CompletedTask;
    }

    public Task SetResultAsync(object result, CancellationToken cancellationToken = default)
    {
        Result = JsonSerializer.SerializeToElement(result, McpSerialization.Options);
        return Task.CompletedTask;
    }
}
