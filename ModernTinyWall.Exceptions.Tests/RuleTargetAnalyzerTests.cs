using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModernTinyWall.Models;
using System;
using System.Collections.Generic;
using System.IO;

namespace ModernTinyWall.Exceptions.Tests;

[TestClass]
public sealed class RuleTargetAnalyzerTests
{
    [TestMethod]
    public void MissingFileInListableLocalFolderIsNotFound()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var present = Path.Combine(folder, "present.exe");
            File.WriteAllBytes(present, []);

            Assert.AreEqual(RuleTargetStatus.Present, RuleTargetAnalyzer.Check(present, RuleTargetFileSystem.Instance).Status);
            var missing = RuleTargetAnalyzer.Check(Path.Combine(folder, "Uninstalled", "app.exe"), RuleTargetFileSystem.Instance);
            Assert.AreEqual(RuleTargetStatus.NotFound, missing.Status);
            StringAssert.Contains(missing.Reason, "Uninstalled");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    public void UncertainLocationsAreNeverReportedAsNotFound()
    {
        var cases = new Dictionary<string, FakeFileSystem>
        {
            [@"\\server\share\app.exe"] = new(),
            [@"%ProgramFiles%\app.exe"] = new(),
            [@"\Device\HarddiskVolume9\app.exe"] = new(),
            [@"E:\app.exe"] = new() { DriveType = DriveType.Removable },
            [@"F:\app.exe"] = new() { DriveType = DriveType.NoRootDirectory },
            [@"G:\app.exe"] = new() { DriveType = DriveType.Network },
            [@"H:\app.exe"] = new() { Ready = false },
            [@"C:\Locked\app.exe"] = new() { Directories = { @"C:\" }, Entries = { @"C:\|Locked" } },
            [@"C:\Denied\app.exe"] = new() { Directories = { @"C:\", @"C:\Denied" }, ListingFails = true },
        };

        foreach (var (path, fileSystem) in cases)
        {
            var check = RuleTargetAnalyzer.Check(path, fileSystem);
            Assert.AreEqual(RuleTargetStatus.CannotVerify, check.Status, path);
            Assert.IsFalse(string.IsNullOrWhiteSpace(check.Reason), path);
        }
    }

    [TestMethod]
    public void SystemAndEmptyTargetsAreNotChecked()
    {
        Assert.AreEqual(RuleTargetStatus.NotChecked, RuleTargetAnalyzer.Check("System", new FakeFileSystem()).Status);
        Assert.AreEqual(RuleTargetStatus.NotChecked, RuleTargetAnalyzer.Check(string.Empty, new FakeFileSystem()).Status);
    }

    [TestMethod]
    public void SummaryRecommendsReviewWithoutAutomaticRemoval()
    {
        Assert.AreEqual(string.Empty, RuleTargetAnalyzer.DescribeSummary(0, 0));
        var summary = RuleTargetAnalyzer.DescribeSummary(2, 1);
        StringAssert.Contains(summary, "2 rules target files not found");
        StringAssert.Contains(summary, "1 target could not be verified");
        StringAssert.Contains(summary, "nothing is deleted automatically");
    }

    private sealed class FakeFileSystem : IRuleTargetFileSystem
    {
        public DriveType DriveType { get; init; } = DriveType.Fixed;
        public bool Ready { get; init; } = true;
        public bool ListingFails { get; init; }
        public HashSet<string> Directories { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);

        public DriveType GetDriveType(string root) => DriveType;
        public bool IsReady(string root) => Ready;
        public bool FileExists(string path) => false;
        public bool DirectoryExists(string path) => Directories.Contains(path);
        public bool HasEntry(string directory, string name) =>
            ListingFails ? throw new UnauthorizedAccessException("Access is denied.") : Entries.Contains($"{directory}|{name}");
    }
}
