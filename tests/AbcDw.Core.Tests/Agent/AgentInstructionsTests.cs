using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Agent;

/// <summary>
/// What the agent is told before a chat: the role of whom it talks with, the engine SQL is
/// written for, and that it has no tools and is not to make up what it cannot see.
/// </summary>
public sealed class AgentInstructionsTests
{
    [Theory]
    [InlineData(UserRole.Consumer, "A consumer reads what the warehouse holds and changes nothing")]
    [InlineData(UserRole.Engineer, "An engineer reads and changes what the warehouse holds")]
    [InlineData(UserRole.Administrator, "An administrator reads and changes what the warehouse holds, and also changes how the deployment is set up")]
    public void TheAgentIsToldTheRoleOfItsUserAndWhatThatRoleMay(UserRole role, string may)
    {
        var told = AgentInstructions.For(role, "PostgreSQL");

        Assert.Contains($"with the role {role}.", told);
        Assert.Contains(may, told);
        Assert.All(Enum.GetValues<UserRole>().Where(other => other != role), other => Assert.DoesNotContain($"the role {other}", told));
    }

    [Fact]
    public void TheAgentIsToldTheEngineAndThatItSeesAndChangesNothing()
    {
        var told = AgentInstructions.For(UserRole.Engineer, "SQL Server");

        Assert.Contains("The database of this deployment runs on SQL Server, so SQL for it is written the way SQL Server reads it.", told);
        Assert.Contains("You have no tools yet. You cannot see this deployment", told);
        Assert.Contains("never say that you looked something up, ran something, or made a change", told);
        Assert.DoesNotContain("PostgreSQL", told);

        // Nor is it to make up the application: it is told the pages there are, and to say when it is not sure.
        Assert.Contains("Its pages are Administration, Reference Data, Data Sources, and Data Transformation.", told);
        Assert.Contains("do not describe one as if it were there", told);

        // It is the same every time, so that what a provider remembers of one request serves the next.
        Assert.Equal(told, AgentInstructions.For(UserRole.Engineer, "SQL Server"));
        Assert.DoesNotContain("{", told);
    }
}
