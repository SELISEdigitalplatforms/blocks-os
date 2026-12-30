using System;
using System.Collections.Generic;
using System.Text;
using Blocks.Genesis;

namespace Blocks.Lmt.Models.Logs
{
    public class LogsByDateRequest : BaseGetsRequest<LogsByLastDateRequestFilter>
    {
        public string? Search { get; set; }
        public string? ServiceName { get; set; }
        public List<string> ServiceNames { get; set; } = [];
    }

    public class LogsByLastDateRequestFilter
    {
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }

        /// <summary>
        /// Id of the oldest log already read, sent with its timestamp as <see cref="EndDate"/> to get the
        /// next page without skipping other logs of the same millisecond.
        /// </summary>
        public string? BeforeId { get; set; }

        public string? Level { get; set; }
        public string? TraceId { get; set; }
        public string? SpanId { get; set; }
    }
}
