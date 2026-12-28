using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System;
using System.Collections.Generic;
using System.Text;

namespace Blocks.Lmt.Models.Logs
{
    [BsonIgnoreExtraElements]
    public class LogProjection
    {
        /// <summary>Tells apart logs that share a millisecond; the client pages from it and keys rows on it.</summary>
        [BsonId]
        [BsonRepresentation(BsonType.ObjectId)]
        public string Id { get; set; } = string.Empty;

        public DateTime? Timestamp { get; set; }
        public string Level { get; set; }
        public string Message { get; set; }
        public string TraceId { get; set; }
        public string SpanId { get; set; }
        public string ServiceName { get; set; } = string.Empty;
        public string ActionName { get; set; } = string.Empty;

        // Serilog has always written the full ex.ToString() -- message, frames and inner
        // exceptions -- to every log document; this class simply never asked for it. Documents
        // written before the field existed have no "Exception" element, which deserialises to
        // the default below rather than failing.
        public string Exception { get; set; } = string.Empty;
    }
}
