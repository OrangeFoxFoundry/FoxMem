using System.Text.Json.Serialization;

namespace FoxMem.Core.Models;

[JsonConverter(typeof(CamelCaseEnumConverter<CandidateStatus>))]
public enum CandidateStatus
{
    Pending,
    Approved,
    Rejected
}
