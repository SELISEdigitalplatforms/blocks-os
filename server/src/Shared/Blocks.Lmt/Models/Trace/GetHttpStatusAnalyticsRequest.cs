using System;
using System.Collections.Generic;
using System.Text;

namespace Blocks.Lmt.Models.Trace
{
    public class GetHttpStatusAnalyticsRequest
    {
        public required DateTime StartTime { get; set; }
        public required DateTime EndTime { get; set; }
        public string? ServiceName { get; set; }
    }
}
