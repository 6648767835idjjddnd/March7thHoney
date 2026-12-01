using MemoryPack;
using March7thHoney.Enums.Avatar;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace March7thHoney.Data.Config.Task;

/// <summary>
///     Predicate selecting <see cref="SuccessTaskList" /> or <see cref="FailedTaskList" /> of a
///     PredicateTaskList by the current Trailblazer gender. The graph value is a
///     <c>GenderTypeEnum</c> name (GENDER_MAN / GENDER_WOMAN).
/// </summary>
[MemoryPackable]
public partial class ByHeroGender : PredicateConfigInfo
{
    [JsonConverter(typeof(StringEnumConverter))]
    public GenderTypeEnum Gender { get; set; } = GenderTypeEnum.GENDER_MAN;
}
