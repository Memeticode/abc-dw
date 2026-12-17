namespace AbcDw;

/// <summary>Someone who may sign in to a deployment, and what they may do in it.</summary>
/// <param name="Name">
/// What the user is called, which tells them from every other user, and is what the changes
/// they make are recorded under. <see cref="UserRules"/> says what it can be.
/// </param>
/// <param name="Role">What the user may do.</param>
/// <param name="IsEnabled">False for a user who is kept and may not sign in.</param>
/// <param name="CreatedAt">When the user was added.</param>
/// <param name="CreatedBy">Who added the user, when that is known.</param>
/// <param name="ChangedAt">When the user's role, or whether they may sign in, was last changed. When they were added, for one never changed.</param>
/// <param name="ChangedBy">Who made that change, when that is known.</param>
/// <remarks>
/// A user says who someone is to AbcDw and nothing of how they prove it: what a user signs in
/// with is kept apart, by what checks it, as <see cref="PasswordSignIn"/> does for a password
/// and <see cref="ProviderSignIn"/> for a provider that says who they are.
/// </remarks>
public sealed record User(
    string Name,
    UserRole Role,
    bool IsEnabled,
    DateTimeOffset CreatedAt,
    string? CreatedBy,
    DateTimeOffset ChangedAt,
    string? ChangedBy);
