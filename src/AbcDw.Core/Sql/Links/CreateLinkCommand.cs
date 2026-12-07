namespace AbcDw;

/// <summary>Makes a link to another server, and hands the database the password it signs in with.</summary>
/// <param name="Link">The link to make.</param>
/// <param name="Password">The password of the link's login on the other server.</param>
/// <remarks>
/// <para>
/// The other server is not asked anything: a link to a server that is not there, or with the
/// wrong password, is made all the same. <see cref="TestLinkQuery"/> finds out whether it reaches.
/// </para>
/// <para>
/// The command fails with <see cref="ArgumentException"/> when the link or the password
/// breaks a rule of <see cref="SqlLinkRules"/>, and with <see cref="InvalidOperationException"/>
/// when there is a link of that name already, when the database cannot make links of the
/// kind, as <see cref="GetLinkKindsQuery"/> tells, or when the database would write the
/// password to its log and cannot be kept from it.
/// </para>
/// </remarks>
public sealed record CreateLinkCommand(SqlLink Link, SqlSecret Password) : ISqlCommand;
