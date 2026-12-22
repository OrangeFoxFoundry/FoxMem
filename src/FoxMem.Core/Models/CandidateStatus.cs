using System.Text.Json;
using System.Text.Json.Serialization;

namespace FoxMem.Core.Models;

[JsonConverter(typeof(CandidateStatusConverter))]
public enum CandidateStatus
{
    Pending,
    Approved,
    Rejected
}

public sealed class CandidateStatusConverter : JsonStringEnumConverter<CandidateStatus>
{
    public CandidateStatusConverter() : base(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
    {
    }
}
