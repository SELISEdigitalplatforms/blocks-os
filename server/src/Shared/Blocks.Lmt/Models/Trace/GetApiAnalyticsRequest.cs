using System;
using System.Collections.Generic;
using System.Text;

namespace Blocks.Lmt.Models.Trace
{
    public class GetApiAnalyticsRequest
    {
        public required DateTime StartTime { get; set; }
        public required DateTime EndTime { get; set; }
        public required string ServiceName { get; set; }
        public string? OperationName { get; set; }
    }
}
