using System.Text.Json.Serialization;

namespace FoxMem.Core.Models;

[JsonConverter(typeof(CamelCaseEnumConverter<MemoryRelationship>))]
public enum MemoryRelationship
{
    Uncertain = 0,
    Duplicate = 1,
    Additional = 2,
    Conflict = 3,
    Unrelated = 4
}
