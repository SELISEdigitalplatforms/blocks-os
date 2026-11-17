using Blocks.Genesis;
using Blocks.Lmt.Models.Trace;
using System;
using System.Collections.Generic;
using System.Text;

namespace Blocks.Lmt.Services.Trace
{
    public interface ITraceService
    {
        Task<BaseQueryListResponse<IQueryable<TraceProjection>>> GetTracesAsync(GetTracesRequest request);
        Task<BaseQueryListResponse<IQueryable<SingleTraceProjection>>> GetTraceAsync(GetTraceRequest request);
        Task<object> GetServiceAnalytics(GetHttpStatusAnalyticsRequest request);
        Task<object> GetOperationalAnalytics(GetApiAnalyticsRequest request);
    }
}
