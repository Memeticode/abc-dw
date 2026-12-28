namespace AbcDw.Server;

// The JSON documents the endpoints for the tags of transformations take and return.

/// <summary>A tag transformations can be marked with.</summary>
/// <param name="Id">The number that stands for the tag, which it keeps when it is given another name.</param>
/// <param name="Name">What the tag is called.</param>
/// <param name="Description">What it means, or null when that was not said.</param>
/// <param name="Color">
/// The colour it is shown in: <c>Red</c>, <c>Orange</c>, <c>Yellow</c>, <c>Green</c>,
/// <c>Teal</c>, <c>Blue</c>, <c>Purple</c>, <c>Pink</c>, or <c>Gray</c>, or null when it has none.
/// </param>
/// <param name="ChangedAt">When it was last saved: created, or changed.</param>
/// <param name="ChangedBy">Who saved it last, when that is known.</param>
/// <param name="TransformationCount">How many transformations are marked with it.</param>
public sealed record TransformationTagDto(
    int Id,
    string Name,
    string? Description,
    DataTransformationTagColor? Color,
    DateTimeOffset? ChangedAt,
    string? ChangedBy,
    int TransformationCount)
{
    /// <param name="tag">The tag.</param>
    /// <param name="counts">How many transformations each tag marks, by its number, without the tags that mark none.</param>
    public static TransformationTagDto From(DataTransformationTag tag, IReadOnlyDictionary<int, int> counts) =>
        new(tag.Id, tag.Name, tag.Description, tag.Color, tag.ChangedAt, tag.ChangedBy, counts.GetValueOrDefault(tag.Id));
}

/// <summary>
/// The request to create or change a tag: it becomes what is given, whole. What is left out,
/// or is empty, is taken away.
/// </summary>
/// <param name="Name">What the tag is called: one line of at most 40 characters. The spaces around it are left out.</param>
/// <param name="Description">What it means, or left out.</param>
/// <param name="Color">The colour to show it in, by its name, or left out for none.</param>
public sealed record TransformationTagRequest(string? Name, string? Description, DataTransformationTagColor? Color = null)
{
    /// <summary>The tag the request asks for.</summary>
    /// <param name="id">The number of the tag that is changed, or 0 for one that is created.</param>
    public DataTransformationTag ToTag(int id = 0) => new()
    {
        Id = id,
        Name = (Name ?? "").Trim(),
        Description = string.IsNullOrWhiteSpace(Description) ? null : Description,
        Color = Color,
    };
}
