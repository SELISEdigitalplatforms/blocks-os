using FluentAssertions;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>The 3-way merge used when the head moved since a working copy's base.</summary>
    public sealed class WorkspaceMergeTests
    {
        private const string Base = "a\nb\nc\nd\ne\n";
        private const string FileA = "lib/a.ts";
        private const string SameEdit = "a\nX\nc\nd\ne\n";

        [Fact]
        public void ChangesInDifferentLines_MergeCleanly()
        {
            var result = ThreeWayMerge.Merge(Base, "a\nB\nc\nd\ne\n", "a\nb\nc\nD\ne\n");

            result.HasConflicts.Should().BeFalse();
            result.Text.Should().Be("a\nB\nc\nD\ne\n");
        }

        [Fact]
        public void SameChangeOnBothSides_IsTakenOnce()
        {
            var result = ThreeWayMerge.Merge(Base, SameEdit, SameEdit);

            result.HasConflicts.Should().BeFalse();
            result.Text.Should().Be(SameEdit);
        }

        [Fact]
        public void DifferentChangesOfTheSameLine_GiveConflictMarkersWithBothSides()
        {
            var result = ThreeWayMerge.Merge(Base, "a\nyours\nc\nd\ne\n", "a\ntheirs\nc\nd\ne\n");

            result.HasConflicts.Should().BeTrue();
            result.Text.Should().Be("a\n<<<<<<< yours\nyours\n||||||| base\nb\n=======\ntheirs\n>>>>>>> theirs\nc\nd\ne\n");
            ThreeWayMerge.HasMarkers(result.Text).Should().BeTrue();
        }

        [Fact]
        public void InsertsAtDifferentPlaces_AreBothKept()
        {
            var result = ThreeWayMerge.Merge(Base, "top\na\nb\nc\nd\ne\n", "a\nb\nc\nd\ne\nend\n");

            result.HasConflicts.Should().BeFalse();
            result.Text.Should().Be("top\na\nb\nc\nd\ne\nend\n");
        }

        [Fact]
        public void LineDiff_FindsTheLongestCommonLines()
        {
            var a = new[] { "x", "a", "b", "c", "y" };
            var b = new[] { "a", "z", "b", "c" };

            LineDiff.Matches(a, b).Should().Equal((1, 0), (2, 2), (3, 3));
        }

        [Fact]
        public async Task DeletedOnOneSide_ChangedOnTheOther_KeepsTheChangedFileAsConflict()
        {
            var blobs = new Dictionary<string, string> { ["h1"] = "one", ["h2"] = "two" };
            var file = (string hash) => new WorkspaceFileRef { Path = FileA, Hash = hash, Size = 3 };

            var result = await WorkspaceMerger.MergeAsync([file("h1")], [], [file("h2")],
                hashes => Task.FromResult<IReadOnlyDictionary<string, string>>(blobs),
                content => Task.FromResult(content));

            result.Files.Should().ContainSingle(f => f.Path == FileA && f.Hash == "h2");
            result.Conflicts.Should().Equal(FileA);
        }

        [Fact]
        public async Task FileAddedOnBothSidesDifferently_IsTextMergedAgainstAnEmptyBase()
        {
            var blobs = new Dictionary<string, string> { ["y"] = "mine\n", ["t"] = "theirs\n" };
            var file = (string hash) => new WorkspaceFileRef { Path = FileA, Hash = hash, Size = 5 };
            var stored = new List<string>();

            var result = await WorkspaceMerger.MergeAsync([], [file("t")], [file("y")],
                hashes => Task.FromResult<IReadOnlyDictionary<string, string>>(blobs),
                content => { stored.Add(content); return Task.FromResult("merged"); });

            result.Conflicts.Should().Equal(FileA);
            stored.Single().Should().Contain(ThreeWayMerge.YoursMarker).And.Contain("mine").And.Contain("theirs");
        }
    }
}
