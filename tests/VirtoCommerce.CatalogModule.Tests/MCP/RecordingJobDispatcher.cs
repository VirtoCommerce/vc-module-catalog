using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using VirtoCommerce.MCP.Core.Models;
using VirtoCommerce.MCP.Core.Services;

namespace VirtoCommerce.CatalogModule.Tests.MCP;

// The MCP module's job dispatcher in the tests: it records what a tool queues and answers with a handle; a test runs the
// job's handler itself.
public class RecordingJobDispatcher : IMcpJobDispatcher
{
    public List<(Type Handler, object Payload, McpJobRequest Request)> Jobs { get; } = [];

    public Task<McpJobHandle> EnqueueAsync<THandler>(RequestContext<CallToolRequestParams> context, object payload, McpJobRequest request)
        where THandler : class
    {
        Jobs.Add((typeof(THandler), payload, request));

        return Task.FromResult(new McpJobHandle
        {
            JobId = $"job-{Jobs.Count}",
            Status = "Queued",
            Title = request.Title,
            TotalCount = request.TotalCount,
            Preview = request.Preview,
            Message = "The job runs in the background. Check its progress with get_job_status.",
        });
    }
}
