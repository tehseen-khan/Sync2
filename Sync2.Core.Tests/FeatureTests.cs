using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Sync2.Cli;
using Sync2.Core.Comparison;
using Sync2.Core.Models;
using Sync2.Core.Network;
using Sync2.Core.Planning;
using Sync2.Core.Profiles;
using static Sync2.Core.Tests.TestData;

namespace Sync2.Core.Tests
{
    [TestFixture]
    public class PlanGuardTests
    {
        private static SyncPlan PlanWithDeletes(int deletes)
        {
            List<DiffItem> diffs = new List<DiffItem>();
            for (int i = 0; i < deletes; i++)
                diffs.Add(new DiffItem("d" + i, null, MakeFile("d" + i, 1, T0), DiffType.RightOnly, null));
            return new SyncPlanner(new CompareOptions()).CreatePlan(diffs, SyncMode.Mirror, null);
        }

        [Test]
        public void LimitsOff_AlwaysAccepts()
        {
            Assert.That(PlanGuard.Check(PlanWithDeletes(500), 500, -1, -1), Is.Null);
        }

        [Test]
        public void AbsoluteLimit_RefusesOnlyAboveLimit()
        {
            SyncPlan plan = PlanWithDeletes(3);
            Assert.That(PlanGuard.Check(plan, 100, 2, -1), Does.Contain("3"));
            Assert.That(PlanGuard.Check(plan, 100, 3, -1), Is.Null);
        }

        [Test]
        public void PercentLimit_RefusesMassDeletion()
        {
            Assert.That(PlanGuard.Check(PlanWithDeletes(60), 100, -1, 50), Is.Not.Null);
            Assert.That(PlanGuard.Check(PlanWithDeletes(50), 100, -1, 50), Is.Null);
        }

        [Test]
        public void PercentLimit_IgnoresSmallDeletionCounts()
        {
            // 5 of 6 items is 83%, but below the minimum count that triggers the percentage rule.
            Assert.That(PlanGuard.Check(PlanWithDeletes(5), 6, -1, 50), Is.Null);
        }

        [Test]
        public void UnauthorizedDeletions_DoNotCount()
        {
            SyncPlan plan = PlanWithDeletes(60);
            foreach (SyncAction action in plan.Actions)
                action.Authorized = false;
            Assert.That(PlanGuard.Check(plan, 100, 0, 10), Is.Null);
        }
    }

    [TestFixture]
    public class CliOptionsTests
    {
        [Test]
        public void NoArguments_ShowsHelp_WithoutError()
        {
            CliOptions options = CliOptions.Parse(new string[0]);
            Assert.That(options.Command, Is.EqualTo(CliCommand.Help));
            Assert.That(options.Error, Is.Null);
        }

        [Test]
        public void Run_ParsesOptions()
        {
            CliOptions options = CliOptions.Parse(new[] { "run", "Plant docs", "--dry-run", "--quiet", "--max-deletes", "5", "--max-delete-percent", "30" });

            Assert.That(options.Error, Is.Null);
            Assert.That(options.Command, Is.EqualTo(CliCommand.Run));
            Assert.That(options.Profile, Is.EqualTo("Plant docs"));
            Assert.That(options.DryRun, Is.True);
            Assert.That(options.Quiet, Is.True);
            Assert.That(options.MaxDeletes, Is.EqualTo(5));
            Assert.That(options.MaxDeletePercent, Is.EqualTo(30));
        }

        [Test]
        public void Run_DefaultsToPercentGuard()
        {
            CliOptions options = CliOptions.Parse(new[] { "run", "x" });
            Assert.That(options.MaxDeletes, Is.EqualTo(-1));
            Assert.That(options.MaxDeletePercent, Is.EqualTo(50));
        }

        [Test]
        public void NoDeleteGuard_TurnsBothLimitsOff()
        {
            CliOptions options = CliOptions.Parse(new[] { "run", "x", "--no-delete-guard" });
            Assert.That(options.MaxDeletes, Is.EqualTo(-1));
            Assert.That(options.MaxDeletePercent, Is.EqualTo(-1));
        }

        [TestCase("run")]
        [TestCase("compare")]
        [TestCase("unschedule")]
        public void MissingProfile_IsAnError(string command)
        {
            Assert.That(CliOptions.Parse(new[] { command }).Error, Is.Not.Null);
        }

        [Test]
        public void UnknownCommandOrOption_IsAnError()
        {
            Assert.That(CliOptions.Parse(new[] { "frobnicate" }).Error, Is.Not.Null);
            Assert.That(CliOptions.Parse(new[] { "run", "x", "--bogus" }).Error, Is.Not.Null);
            Assert.That(CliOptions.Parse(new[] { "run", "two", "words" }).Error, Is.Not.Null);
        }

        [TestCase("--max-delete-percent", "150")]
        [TestCase("--max-delete-percent", "abc")]
        [TestCase("--max-deletes", "-1")]
        public void InvalidNumbers_AreRejected(string option, string value)
        {
            Assert.That(CliOptions.Parse(new[] { "run", "x", option, value }).Error, Is.Not.Null);
        }

        [Test]
        public void Schedule_RequiresExactlyOneSchedule()
        {
            Assert.That(CliOptions.Parse(new[] { "schedule", "x" }).Error, Is.Not.Null);
            Assert.That(CliOptions.Parse(new[] { "schedule", "x", "--daily", "02:30", "--every-minutes", "5" }).Error, Is.Not.Null);

            CliOptions daily = CliOptions.Parse(new[] { "schedule", "x", "--daily", "2:30" });
            Assert.That(daily.Error, Is.Null);
            Assert.That(daily.DailyAt, Is.EqualTo(new TimeSpan(2, 30, 0)));

            CliOptions minutes = CliOptions.Parse(new[] { "schedule", "x", "--every-minutes", "15" });
            Assert.That(minutes.Error, Is.Null);
            Assert.That(minutes.EveryMinutes, Is.EqualTo(15));
        }

        [Test]
        public void Schedule_RejectsBadTime()
        {
            Assert.That(CliOptions.Parse(new[] { "schedule", "x", "--daily", "25:99" }).Error, Is.Not.Null);
        }
    }

    [TestFixture]
    public class TaskSchedulerCommandTests
    {
        [Test]
        public void DailyTask_HasExpectedArguments()
        {
            string arguments = TaskSchedulerCommand.BuildCreateArguments(
                @"C:\Tools\Sync2c.exe", "Plant docs", "abc123", new TimeSpan(2, 30, 0), 0, false);

            Assert.That(arguments, Is.EqualTo(
                @"/Create /F /TN ""Sync2\Plant docs"" /TR ""\""C:\Tools\Sync2c.exe\"" run \""abc123\"" --quiet"" /SC DAILY /ST 02:30"));
        }

        [Test]
        public void MinuteTask_AndDryRun()
        {
            string arguments = TaskSchedulerCommand.BuildCreateArguments(
                @"C:\Tools\Sync2c.exe", "X", "id1", null, 15, true);

            Assert.That(arguments, Does.Contain("/SC MINUTE /MO 15"));
            Assert.That(arguments, Does.Contain("--dry-run"));
        }

        [Test]
        public void NeedsExactlyOneSchedule()
        {
            Assert.Throws<ArgumentException>(() =>
                TaskSchedulerCommand.BuildCreateArguments(@"C:\a.exe", "X", "id", null, 0, false));
            Assert.Throws<ArgumentException>(() =>
                TaskSchedulerCommand.BuildCreateArguments(@"C:\a.exe", "X", "id", TimeSpan.FromHours(1), 5, false));
        }

        [Test]
        public void TaskName_ReplacesInvalidCharacters()
        {
            Assert.That(TaskSchedulerCommand.TaskName("Docs: A/B"), Is.EqualTo("Sync2\\Docs_ A_B"));
            Assert.That(TaskSchedulerCommand.BuildDeleteArguments("X"), Is.EqualTo("/Delete /F /TN \"Sync2\\X\""));
        }
    }

    [TestFixture]
    public class NetworkTests
    {
        [Test]
        public void IsUncPath_RecognizesNetworkPathsOnly()
        {
            Assert.That(NetworkConnection.IsUncPath(@"\\srv\share\x"), Is.True);
            Assert.That(NetworkConnection.IsUncPath(@"C:\x"), Is.False);
            Assert.That(NetworkConnection.IsUncPath(@"\\?\C:\long"), Is.False);
            Assert.That(NetworkConnection.IsUncPath(null), Is.False);
        }

        [Test]
        public void GetShareRoot_ReturnsServerAndShare()
        {
            Assert.That(NetworkConnection.GetShareRoot(@"\\srv\share\a\b"), Is.EqualTo(@"\\srv\share"));
            Assert.That(NetworkConnection.GetShareRoot(@"\\srv"), Is.Null);
            Assert.That(NetworkConnection.GetShareRoot(@"D:\a"), Is.Null);
        }

        [Test]
        public void CredentialProtector_RoundTrips_AndHidesPlainText()
        {
            string protectedText = CredentialProtector.Protect("s3cret!");

            Assert.That(protectedText, Is.Not.Empty);
            Assert.That(protectedText, Does.Not.Contain("s3cret"));
            Assert.That(CredentialProtector.Unprotect(protectedText), Is.EqualTo("s3cret!"));
        }

        [Test]
        public void CredentialProtector_EmptyStaysEmpty()
        {
            Assert.That(CredentialProtector.Protect(string.Empty), Is.Empty);
            Assert.That(CredentialProtector.Unprotect(string.Empty), Is.Empty);
        }

        [TestCase("AAAAAAAA")]
        [TestCase("%%% not base64 %%%")]
        public void CredentialProtector_RejectsForeignOrDamagedText(string text)
        {
            Assert.Throws<InvalidOperationException>(() => CredentialProtector.Unprotect(text));
        }
    }

    [TestFixture]
    public class ProfileLoginTests
    {
        private static SyncProfile Profile()
        {
            SyncProfile p = new SyncProfile();
            p.Name = "Net";
            p.LeftPath = @"C:\Data";
            p.RightPath = @"\\server\share\Data";
            p.BackupEnabled = false;
            return p;
        }

        private static bool HasProblem(IList<string> problems, string text)
        {
            return problems.Any(m => m.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        [Test]
        public void LoginOnNetworkPath_WithPassword_IsValid()
        {
            SyncProfile p = Profile();
            p.RightUser = @"CORP\tehseen";
            p.RightPasswordProtected = CredentialProtector.Protect("pw");
            Assert.That(p.Validate(), Is.Empty);
        }

        [Test]
        public void LoginWithoutPassword_IsRejected()
        {
            SyncProfile p = Profile();
            p.RightUser = @"CORP\tehseen";
            Assert.That(HasProblem(p.Validate(), "needs a password"), Is.True);
        }

        [Test]
        public void LoginOnLocalPath_IsRejected()
        {
            SyncProfile p = Profile();
            p.LeftUser = "someone";
            p.LeftPasswordProtected = CredentialProtector.Protect("pw");
            Assert.That(HasProblem(p.Validate(), "only used for network paths"), Is.True);
        }
    }
}
