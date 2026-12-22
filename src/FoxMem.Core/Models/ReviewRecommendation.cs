using System.Text.Json.Serialization;

namespace FoxMem.Core.Models;

[JsonConverter(typeof(CamelCaseEnumConverter<ReviewRecommendation>))]
public enum ReviewRecommendation
{
    [JsonStringEnumMemberName("review_uncertain")]
    Uncertain,
    [JsonStringEnumMemberName("review_new")]
    New,
    [JsonStringEnumMemberName("review_duplicate")]
    Duplicate,
    [JsonStringEnumMemberName("review_additional")]
    Additional,
    [JsonStringEnumMemberName("review_conflict")]
    Conflict
}
