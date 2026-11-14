using System;
using System.Globalization;

namespace Sync2.Cli
{
    public enum CliCommand
    {
        Help,
        List,
        Compare,
        Run,
        Schedule,
        Unschedule
    }

    /// <summary>Parsed command line. <see cref="Error"/> is set (instead of throwing) when the arguments are invalid.</summary>
    public sealed class CliOptions
    {
        public const string HelpText =
@"Sync2c - command-line runner for Sync2 profiles (uses the profiles created in the Sync2 app)

Usage:
  Sync2c list
  Sync2c compare  <profile>
  Sync2c run      <profile> [--dry-run] [--quiet] [--max-deletes N] [--max-delete-percent P] [--no-delete-guard]
  Sync2c schedule <profile> (--daily HH:mm | --every-minutes N) [--dry-run]
  Sync2c unschedule <profile>

  <profile> is the profile name or id. Names containing spaces must be quoted.

Run executes exactly what the app would pre-select: all non-conflicting actions. Conflicts are never resolved
unattended; they are reported and left alone.

Safety guard (run): the run is aborted before anything is changed when the plan deletes more than
--max-deletes items, or more than --max-delete-percent percent of all items (default 50, only from 10 deletions on).
--no-delete-guard turns both limits off.

Exit codes:
  0 success                     1 finished, but items were skipped/failed/in conflict or folders were unreadable
  2 invalid usage or error      3 aborted by the safety guard (nothing changed)
  4 cancelled                   5 not enough disk space (nothing changed)
  6 profile already running";

        public CliCommand Command { get; private set; }
        public string Profile { get; private set; }
        public bool DryRun { get; private set; }
        public bool Quiet { get; private set; }

        /// <summary>Absolute deletion limit; negative = off.</summary>
        public int MaxDeletes { get; private set; } = -1;

        /// <summary>Deletion limit in percent of all compared items; negative = off.</summary>
        public int MaxDeletePercent { get; private set; } = 50;

        public TimeSpan? DailyAt { get; private set; }
        public int EveryMinutes { get; private set; }
        public string Error { get; private set; }

        public static CliOptions Parse(string[] args)
        {
            CliOptions options = new CliOptions();
            if (args == null || args.Length == 0 || IsHelp(args[0]))
            {
                options.Command = CliCommand.Help;
                return options;
            }

            switch (args[0].ToLowerInvariant())
            {
                case "list": options.Command = CliCommand.List; break;
                case "compare": options.Command = CliCommand.Compare; break;
                case "run": options.Command = CliCommand.Run; break;
                case "schedule": options.Command = CliCommand.Schedule; break;
                case "unschedule": options.Command = CliCommand.Unschedule; break;
                default:
                    return options.Fail("Unknown command: " + args[0]);
            }

            for (int i = 1; i < args.Length; i++)
            {
                string arg = args[i];
                if (!arg.StartsWith("--", StringComparison.Ordinal))
                {
                    if (options.Profile != null)
                        return options.Fail("Unexpected argument: " + arg + " (quote profile names that contain spaces)");
                    options.Profile = arg;
                    continue;
                }

                switch (arg.ToLowerInvariant())
                {
                    case "--dry-run":
                        options.DryRun = true;
                        break;
                    case "--quiet":
                        options.Quiet = true;
                        break;
                    case "--no-delete-guard":
                        options.MaxDeletes = -1;
                        options.MaxDeletePercent = -1;
                        break;
                    case "--max-deletes":
                    {
                        int value;
                        if (!TryReadInt(args, ref i, 0, int.MaxValue, out value))
                            return options.Fail("--max-deletes needs a whole number >= 0.");
                        options.MaxDeletes = value;
                        break;
                    }
                    case "--max-delete-percent":
                    {
                        int value;
                        if (!TryReadInt(args, ref i, 0, 100, out value))
                            return options.Fail("--max-delete-percent needs a whole number from 0 to 100.");
                        options.MaxDeletePercent = value;
                        break;
                    }
                    case "--every-minutes":
                    {
                        int value;
                        if (!TryReadInt(args, ref i, 1, 1439, out value))
                            return options.Fail("--every-minutes needs a whole number from 1 to 1439.");
                        options.EveryMinutes = value;
                        break;
                    }
                    case "--daily":
                    {
                        if (i + 1 >= args.Length)
                            return options.Fail("--daily needs a time such as 02:30.");
                        i++;
                        DateTime time;
                        if (!DateTime.TryParseExact(args[i], new[] { "H:mm", "HH:mm" }, CultureInfo.InvariantCulture,
                                                    DateTimeStyles.None, out time))
                            return options.Fail("--daily needs a time such as 02:30.");
                        options.DailyAt = time.TimeOfDay;
                        break;
                    }
                    default:
                        return options.Fail("Unknown option: " + arg);
                }
            }

            return options.Validate();
        }

        private CliOptions Validate()
        {
            bool needsProfile = Command != CliCommand.List;
            if (needsProfile && string.IsNullOrWhiteSpace(Profile))
                return Fail("The command needs a profile name or id.");

            if (Command == CliCommand.Schedule)
            {
                bool daily = DailyAt.HasValue;
                bool minutes = EveryMinutes > 0;
                if (daily == minutes)
                    return Fail("schedule needs exactly one of --daily HH:mm or --every-minutes N.");
            }
            return this;
        }

        private CliOptions Fail(string message)
        {
            Command = CliCommand.Help;
            Error = message;
            return this;
        }

        private static bool IsHelp(string arg)
        {
            string text = arg.ToLowerInvariant();
            return text == "help" || text == "-h" || text == "--help" || text == "/?";
        }

        private static bool TryReadInt(string[] args, ref int index, int min, int max, out int value)
        {
            value = 0;
            if (index + 1 >= args.Length)
                return false;
            index++;
            return int.TryParse(args[index], NumberStyles.None, CultureInfo.InvariantCulture, out value)
                   && value >= min && value <= max;
        }
    }
}
