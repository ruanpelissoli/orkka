namespace Orkka.Tests.Execution;

using FluentAssertions;
using Orkka.Modules.Tasks.Contracts;

/// <summary>A tracker task's branch: the ticket source's template, always a valid git ref.</summary>
public sealed class TrackerBranchNameTests
{
    [Theory]
    [InlineData(null, TaskType.Feature, "SHOP-12", "[SHOP-12] Add invoice export", "feature/SHOP-12-add-invoice-export")]
    [InlineData("{type}/{key}-{slug}", TaskType.BugFix, "SHOP-7", "[SHOP-7] Totals off by one cent", "bugfix/SHOP-7-totals-off-by-one-cent")]
    [InlineData("{key}", TaskType.Feature, "4567", "Whatever", "4567")]
    [InlineData("users/dana/{key}", TaskType.Refactor, "AB-1", "x", "users/dana/AB-1")]
    [InlineData("{type}/{key}-{slug}", TaskType.Improvement, "SHOP-3", "Ação: résumé — émail!!", "improvement/SHOP-3-acao-resume-email")]
    public void RendersTheTemplate(string? template, TaskType type, string key, string title, string expected)
        => TrackerBranchName.Render(template, type, key, title).Should().Be(expected);

    [Theory]
    [InlineData(TaskType.Feature, "COMPLIANCE-1234", "[COMPLIANCE-1234] Add new field", "feature/COMPLIANCE-1234-add-new-field")]
    [InlineData(TaskType.BugFix, "4567", "Fix résumé", "hotfix/4567-fix-resume")]
    [InlineData(TaskType.Improvement, "acme/web#19", "[acme/web#19] Improve UX", "feature/acme-web-19-improve-ux")]
    [InlineData(TaskType.Refactor, "APP-12", "!!!", "feature/APP-12")]
    public void ProjectStandard_OverridesTheSourceTemplate(TaskType type, string key, string title, string expected)
        => TrackerBranchName.Render("users/me/{key}", type, key, title, "auto").Should().Be(expected);

    [Theory]
    [InlineData("auto", "Breaking Change", "breaking")]
    [InlineData("auto", "breaking", "breaking")]
    [InlineData("auto", "HOTFIX", "hotfix")]
    [InlineData("feature", "breaking", "feature")]
    [InlineData("hotfix", "feature", "hotfix")]
    [InlineData("breaking", "hotfix", "breaking")]
    public void ProjectStandard_CanOmitTitleAndForcePrefix(string mode, string label, string expected)
        => TrackerBranchName.Render(null, TaskType.Feature, "APP-7", "Title", mode, false, [label])
            .Should().Be($"{expected}/APP-7");

    [Fact]
    public void ProjectStandard_PreservesLongGitHubIssueNumbersAndLabelPriority()
    {
        var key = $"acme/{new string('x', 115)}#12345";
        var name = TrackerBranchName.Render(null, TaskType.Feature, key, "New API", "auto",
            labels: ["feature", "HotFix", "Breaking-Change"]);
        name.Should().StartWith("breaking/acme-").And.EndWith("-12345");
        name!.Length.Should().BeLessThanOrEqualTo(120);
    }

    [Fact]
    public void LongTitles_AreCut()
    {
        var name = TrackerBranchName.Render(null, TaskType.Feature, "SHOP-12",
            "Add an export of every invoice the customer ever received, in CSV and XLSX, with totals");

        name.Should().StartWith("feature/SHOP-12-add-an-export");
        name!.Length.Should().BeLessThanOrEqualTo(120);
        name.Should().NotEndWith("-");
    }

    [Theory]
    [InlineData("../{key}..lock")]
    [InlineData("  {key} with spaces~^:?*[\\")]
    [InlineData("//{key}//.hidden/")]
    public void UnsafeTemplates_StillMakeAValidRef(string template)
    {
        var name = TrackerBranchName.Render(template, TaskType.Feature, "SHOP-12", "t");

        name.Should().NotBeNullOrEmpty();
        name.Should().NotContain("..").And.NotContain(" ").And.NotContain("~").And.NotContain(":")
            .And.NotStartWith("/").And.NotEndWith("/").And.NotEndWith(".lock").And.NotEndWith(".");
        name!.Split('/').Should().OnlyContain(part => part.Length > 0 && !part.StartsWith('.'));
    }
}
