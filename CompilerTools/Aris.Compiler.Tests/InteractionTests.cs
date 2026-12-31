using System.Text;
using Aris.Compiler.Cli;
using ArisStudio;

namespace Aris.Compiler.Tests;

internal static class InteractionTests
{
    internal static void Run(Generation g)
    {
        ScriptPreprocessResult Compile(string source) => ScriptPreprocessorCore.ProcessDetailed(
            CompilerService.Split(source, "normal"), g.Capabilities, g.Catalog, g.Resolver);
        foreach (var (load, factor, idle) in new[] {
            ("load spr hero", 1f, null), ("load sprC hero scale=0.85", 1f, null),
            ("load spr hero Day scale=0.85", .85f, null), ("load spr hero Day idle=00", 1f, "00"),
            ("load sprC hero Day/Different idle=Idle_01 scale=1.25", 1.25f, "Idle_01"),
            ("load spr hero \"A B\" scale=1 idle=\"Wait A\"", 1f, "Wait A"),
            ("load spr hero Day idle=\"a\\\"b\"", 1f, "a\"b"),
            ("load spr hero Day idle=\"pose\\new A\"", 1f, "pose\\new A"),
            ("load spr hero Hero.skel legacy", 1f, null)
        })
        {
            Test.Require(ScriptPreprocessorCore.TrySpriteOptions(load, out var scale, out var initial)
                && scale == factor && idle == initial, load);
            Test.Require(!Compile(load).DiagnosticDetails.Any(d => d.Code == "InvalidSpriteOptions"), load);
        }
        foreach (var tail in new[] { "scale=0", "scale=-1", "scale=NaN", "scale=1e999", "idle=", "idle=\"\"",
            "scale=1 scale=2", "idle=A idle=B", "idle=A other", "legacy scale=0.5", "idle=\"A B", "scale=1 idle=" })
        {
            var load = "load spr hero Day " + tail;
            Test.Require(!ScriptPreprocessorCore.TrySpriteOptions(load, out var scale, out var idle)
                && scale == 1f && idle == null, tail);
            var parsed = Compile(load);
            Test.Require(parsed.ExpandedLines.Contains(load)
                && parsed.DiagnosticDetails.Any(d => d.Code == "InvalidSpriteOptions"), tail);
        }
        foreach (var (command, multiplier, expectedSeconds) in new[] {
            ("cam shake 1", 1f, .6f), ("camera shake 2 0", 2f, .6f),
            ("cam shake 0 1", 0f, 1f), ("cam shake .8 .5", .8f, .5f),
            ("cam shake official", 1f, .6f), ("cam shake OFFICIAL 2 0", 2f, .6f),
            ("cam shake official 0.8 0.5", .8f, .5f), ("cam shake official 0", 0f, .6f)
        })
        {
            Test.Require(ScriptPreprocessorCore.TryCameraShake(command.Split(' '), .6f, out var power, out var time)
                && power == multiplier && time == expectedSeconds, command);
        }
        foreach (var command in new[] { "cam shake", "cam shake bad", "cam shake NaN" })
            Test.Require(!ScriptPreprocessorCore.TryCameraShake(command.Split(' '), .6f, out _, out _), command);
        const string shakeCast = "load spr aris aris_spr\nload pic A bg BG_Room layer=bg\nload end\n";
        foreach (var args in new[] { "0", "20 0", "20 .5 6", "32 2 9" })
            Test.Require(Compile(shakeCast + "s aris shakeRandom " + args + "\npic A shakeX " + args +
                "\nat 1 pic A shakeY " + args + "\naris shakeRandom " + args + "\nspr shakeRandom aris " + args)
                .Diagnostics.Count == 0, "shake " + args);
        foreach (var args in new[] { "", "-1", "1 -1", "1 2 0", "1 .4 1.5", "1 NaN", "1 2 3 4" })
        {
            Test.Require(Compile(shakeCast + "s aris shakeRandom " + args).DiagnosticDetails.Any(d => d.Code == "InvalidShake"), args);
            Test.Require(!ScriptPreprocessorCore.TryPicture("pic A shakeRandom " + args, out _), args);
        }
        Test.Require(ScriptPreprocessorCore.TryPicture("pic A shakeX 30", out var sample), "defaults");
        var pulse = new StageShake("A", sample.Shake);
        pulse.Advance(1f/12);
        Test.Require(Math.Abs(pulse.Sample(1).x - 30) < .001 && pulse.Sample(1).y == 0, "first peak");
        pulse.Advance(1f/6);
        Test.Require(Math.Abs(pulse.Sample(2).y + 20) < .001 && pulse.Sample(2).x == 0, "second peak");
        pulse.Advance(.25f);
        Test.Require(!pulse.Active && pulse.Sample() == (0, 0), "return to base");
        var tracks = Compile("load spr aris aris_spr\nload end\ns aris spine 010 once track=2147483647\ns aris spine \"A B\" loop track=12\ns aris trackclear track=12\ns aris trackclear all");
        var slots = ScriptPreprocessorCore.AnimationTrackMap(tracks.ExpandedLines);
        Test.Require(tracks.Diagnostics.Count == 0 && slots.Count == 2 && slots[12] == 5 && slots[int.MaxValue] == 6,
            "Compact logical tracks and quoted names: " + string.Join(" | ", tracks.ExpandedLines));
        foreach (var bad in new[] { "spine 01 track=2147483648", "spine 01 track=-1", "spine 01 once loop", "trackclear", "trackclear all 1" })
            Test.Require(Compile("load spr aris aris_spr\nload end\ns aris " + bad).DiagnosticDetails.Any(d => d.Code == "InvalidSpineTrack"), bad);
        foreach (var (args, expected, repeat) in new[] { ("0", 0, false), ("track=0", 0, true), ("2 0", 2, false),
            ("2 1", 2, true), ("false 2", 2, false), ("once track=12", 12, false), ("2147483647 true", int.MaxValue, true) })
            Test.Require(ScriptPreprocessorCore.AnimationOptions(args.Split(' '), 0, true, out var slot, out var loop)
                && slot == expected && repeat == loop, "l2d anim " + args);

        var backgrounds = Compile("""
            load bg reveal room
            load bg 123 sky
            load bg A night
            load end
            bg reveal
            bg reveal 0.5
            bg reveal A
            bg reveal "123"
            """);
        Test.Require(backgrounds.Diagnostics.Count == 0 &&
            backgrounds.ExpandedLines.Where(s => s.StartsWith("bg ")).SequenceEqual(
                new[] { "bg set reveal", "bg set reveal 0.5", "bg reveal A", "bg reveal 123" }),
            "bg reveal and legacy shorthand: " + string.Join(" | ", backgrounds.ExpandedLines));

        const string covers = "load cover A photo\nload cover \"A B\" photo\nload end\n";
        foreach (var command in new[] { "cover set A", "cover set a", "cover set \"a\"", "cover set `A`",
            "cover  set\t\"A B\"", "cover set `a b`", "cover set 123", "cover set newPhoto" })
        {
            var omitted = Compile(covers + command);
            foreach (var zero in new[] { "0", "-0.0", "+.0", "00.", "0e-3", "0E+4" })
            {
                var line = command + " " + zero;
                var coverResult = Compile(covers + line);
                Test.Equal(omitted.ExpandedLines.Last(), coverResult.ExpandedLines.Last(), line);
                Test.Require(coverResult.ImplicitPreloadCommands.SequenceEqual(omitted.ImplicitPreloadCommands)
                    && coverResult.ExpandedToSourceLine.SequenceEqual(omitted.ExpandedToSourceLine), line);
            }
        }
        foreach (var line in new[] { "cover set A 0.5", "cover set A -1", "cover set A 1e-8", "cover set A 1e-80",
            "cover set A -1e-800", "cover set A NaN", "cover set A Infinity", "cover set A bad", "cover set A 0 extra",
            "cover set A 0e", "cover set A 0s", "cover set A .", "cover set A \"0\"", "cover set A 0\"\"",
            "cover set A `0`", "cover set A \"0", "cover set \"\" 0", "cover set \" \" 0",
            "cover show A 0", "cover showD A 0", "cover setD A 0", "cover SET A 0", "COVER set A 0" })
            Test.Equal(line, Compile(covers + line).ExpandedLines.Last(), line);

        // Canonicalization can erase embedded quotes or supply a missing separator.
        foreach (var line in new[] { "cover se\"t\" \"A\" 0", "co`ve`r set a 0", "cover set\"\" a 0",
            "cover`` set a 0", "cover set a\"\" 0", "cover set a`` 0", "cover set \"a\"0",
            "cover set `a`0", "cover set a 0\"\"" })
            Test.Equal("cover set A 0", Compile(covers + line).ExpandedLines.Last(), line);
        foreach (var id in new[] { "A", "alpha", "hl", "offset", "`A B`" })
            Test.Equal($"cover set {id} 0", Compile(covers + $"cover {id} 0").ExpandedLines.Last(), id);
        foreach (var prefix in new[] { "at 0.2 ", "delay 0.2 ", "beat:\n  " })
        {
            var beat = prefix.StartsWith("beat");
            foreach (var (line, expected) in new[] { ("cover set a 0", "cover set A"), ("cover A 0", "cover set A 0") })
            {
                var coverResult = Compile(covers + prefix + line + (beat ? "\nend beat" : ""));
                Test.Equal((beat ? "" : prefix) + expected, coverResult.ExpandedLines.Last(), prefix + line);
                Test.Equal(beat ? 5 : 4, coverResult.ExpandedToSourceLine.Last(), prefix + line);
            }
        }

        var alpha = Compile("""
            load bg alpha room
            load cover alpha pic
            load end
            bg alpha
            bg alpha 0.5
            cover alpha 0.5
            bg alpha 0 1
            cover alpha alpha 0.4
            """);
        Test.Require(alpha.Diagnostics.Count == 0 &&
            alpha.ExpandedLines.Where(s => s.StartsWith("bg ") || s.StartsWith("cover ")).SequenceEqual(
                new[] { "bg set alpha", "bg alpha 0.5", "cover set alpha 0.5", "bg alpha 0 1", "cover alpha alpha 0.4" }),
            "alpha vs ID: " + string.Join(" | ", alpha.ExpandedLines));
        var properties = Compile("""
            load spr a aris_spr
            load spr b midori_spr
            load pic P cover card.png layer=fg
            load end
            spr alpha a+b 0.5 1
            spr alpha front 0
            bg hl 0.5
            bg "hl" 2
            cover hl
            cover hl 0.5
            cover hl A 0.2 1
            pic hl P 0.2
            text bgAlpha 0.5
            """);
        foreach (var expected in new[] { "spr alpha a 0.5 1", "spr alpha b 0.5 1", "spr alpha front 0", "bg hl 0.5", "bg set hl 2",
            "cover set hl", "cover set hl 0.5", "cover hl A 0.2 1", "pic hl P 0.2", "text bgAlpha 0.5" })
            Test.Require(properties.ExpandedLines.Contains(expected), expected + ": " + string.Join(" | ", properties.ExpandedLines));
        foreach (var badProperty in new[] { "bg alpha 2", "bg hl 2", "bg hl 1.00000001", "bg alpha \"0.5\"", "cover alpha A \"0.5\"", "cover hl A -1", "text bgAlpha -1", "text bgAlpha 1 -2", "text bgAlpha", "spr alpha a 2" })
        {
            var rejected = Compile("load spr a aris_spr\nload end\n" + badProperty);
            Test.Require(rejected.Diagnostics.Count > 0 && !rejected.ExpandedLines.Contains(badProperty) &&
                !rejected.ExpandedLines.Any(line => line.StartsWith("bg set ")), badProperty);
        }
        foreach (var invalid in new[] { "bg alpha 1.2 1", "bg alpha NaN 0", "cover alpha A 1 -1", "bg alpha 1 2 3", "cover alpha \"\" 0 1", "cover alpha \"  \" 0 1" })
        {
            var bad = Compile(invalid);
            Test.Require(bad.DiagnosticDetails.Any(d => d.Code == "InvalidImageAlpha") &&
                !bad.ExpandedLines.Any(l => l.StartsWith("cover alpha ") || l.StartsWith("bg alpha ")), invalid);
        }

        foreach (var fps in new[] { 30, 60 })
        {
            foreach (var waitSec in new[] { 0f, 0.1f, 0.25f, 0.4f, 0.5f, 0.8f })
            {
                // Independent oracle: normal playback compares at each frame.
                int frame = 0;
                while ((float)((double)frame / fps) < waitSec) frame++;
                Test.Equal((float)((double)frame / fps), ScenarioAdvanceRules.ReplayWaitSeconds(waitSec, fps),
                    $"background replay wait {waitSec} at {fps} fps");
            }
        }
        Test.Equal(0.25f, ScenarioAdvanceRules.ReplayWaitSeconds(0.25f, 0), "live seek uses script seconds");
        Test.Equal(16f / 60, 2 * ScenarioAdvanceRules.ReplayWaitSeconds(0.125f, 60),
            "successive waits each start on a frame boundary");

        foreach (var fps in new[] { 24, 25, 30, 48, 50, 60, 90, 120 })
        {
            var elapsed = 0f;
            for (var frame = 1; frame <= 8000; ++frame)
            {
                elapsed += 1f / fps;
                if (frame <= 180 || frame % 31 == 0)
                    Test.Equal(frame, ScenarioAdvanceRules.ReplayDelayFrames(elapsed, fps), $"delay frame {frame} at {fps}");
            }
        }
        Test.Equal(61, ScenarioAdvanceRules.ReplayDelayFrames(1f, 60), "one second coroutine");
        // CharacterActions.json retains six decimals. Using 107f / 60 shifts the 30 fps boundary.
        Test.Equal(93, ScenarioAdvanceRules.ReplayDelayFrames(1.783333f - .25f, 60), "Auto exit at 60 fps");
        Test.Equal(46, ScenarioAdvanceRules.ReplayDelayFrames(1.783333f - .25f, 30), "Auto exit at 30 fps");
        Test.Equal(15, 5 * ScenarioAdvanceRules.ReplayDelayFrames(.04f, 60), "five separately scheduled layers");
        Test.Equal(0, ScenarioAdvanceRules.ReplayDelayFrames(0f, 60), "immediate wrapper");
        Test.Equal(int.MaxValue, ScenarioAdvanceRules.ReplayDelayFrames(float.MaxValue, 60), "stalled float addition");

        var visibility = Compile("""
            option showscript off
            choice(2, showscript=on):
            - "A"
              sensei(showscript=off): "X" | "Y"
            - "B"
              wait 1
            end choice
            sensei: "showscript=on"
            beat:
              sensei(showscript=on): "Z"
            end beat
            choice(showscript=off):
            - "Done"
            end choice
            """);
        var buttons = visibility.ExpandedLines.Where(s => s.StartsWith("button")).ToArray();
        Test.Require(visibility.Diagnostics.Count == 0 && buttons.Length == 5 &&
            buttons[0].StartsWith("buttonS 2 ") && buttons[1].Contains("`Y`") &&
            visibility.ExpandedLines.Count(s => s.StartsWith("option ")) == 1 &&
            buttons.Select(s => ScriptPreprocessorCore.SelectionShowsScript(s, false)).SequenceEqual(new[] { true, false, false, true, false }) &&
            buttons.Select(s => ScriptPreprocessorCore.SelectionShowsScript(s, true)).SequenceEqual(new[] { true, false, true, true, false }),
            "per-selection visibility, timed choice, labels and beat: " + string.Join(" | ", visibility.ExpandedLines));
        var hide = Compile("""
            load spr aris aris_spr
            load end
            s aris al f3
            beat:
              hide aris@f3
            end beat
            aris(pos=f2): "Back"
            """);
        Test.Require(hide.Diagnostics.Count == 0, string.Join("\n", hide.Diagnostics));
        Test.Require(hide.ExpandedLines.Contains("s aris hide"), "hide strips the slot inside a beat");
        Test.Require(hide.ExpandedLines.Contains("spr show aris f2"), "hidden sprite re-enters on positioned dialogue");

        foreach (var hideGroup in new[] { "s hideD #all", "s front hideD", "s back hide" })
        {
            var slot = hideGroup == "s back hide" ? "b2" : "f2";
            var group = Compile($"load spr a hero\nload end\ns a show {slot}\n{hideGroup}\na(pos=f3): \"Back\"");
            Test.Require(group.ExpandedLines.Contains("spr show a f3") && !group.ExpandedLines.Contains("s a pos f3"),
                $"{hideGroup} must permit re-entry: {string.Join(" | ", group.ExpandedLines)}");
        }

        const string pair = "load spr a hero\nload spr b friend\nload end\n";
        Test.Require(ScriptPreprocessorCore.TryReadMoveY(new[] { "-10" }, 0, out var y, out var speed, out _) &&
            y == -10 && speed == null, "omitted movey speed requests the default tween");
        foreach (var value in new[] { 0, -1, 10 })
            Test.Require(ScriptPreprocessorCore.TryReadMoveY(new[] { "-10", value.ToString() }, 0, out _, out speed, out _) &&
                speed == value, "preserve explicit movey speed " + value);
        foreach (var command in new[] { "s a movey -10", "spr movey a -10 0", "a moveY -10 10", "s all movey .5 -1",
            "s movey show", "bg movey", "s a y -10" })
            Test.Require(!Compile(pair + command).DiagnosticDetails.Any(d => d.Code == "InvalidMoveY"), command);
        foreach (var command in new[] { "s a movey", "s a movey NaN", "spr moveY a -10 bad", "a movey 1 1e50",
            "s front movey -10 Infinity", "at 0 s a movey 2 1x", "beat:\n  s a movey -10 NaN\nend beat",
            "a(act=\"movey -10 bad\"): \"Test\"", "s a movey -10 \"10\"" })
            Test.Require(Compile(pair + command).DiagnosticDetails.Count(d =>
                d.Code == "InvalidMoveY" && d.Severity == "Warning" && d.SourceLine == (command.StartsWith("beat") ? 5 : 4)) == 1,
                "warn once on invalid movey: " + command);
        foreach (var time in new[] { "0s", "0.5s", ".3S", "2s" })
        {
            Test.Require(ScriptPreprocessorCore.TryReadMoveTiming(time, out speed, out var duration) &&
                speed == null && duration == float.Parse(time.TrimEnd('s', 'S'), System.Globalization.CultureInfo.InvariantCulture), time);
            foreach (var command in new[] { "s a movex f1 ", "spr moveY a -4 ", "a move 2 ", "s a movexy -2 1.5 ", "spr moveXY a 0 0 ", "a movexy 2 1 " })
                Test.Require(!Compile(pair + command + time).DiagnosticDetails.Any(d => d.Code.StartsWith("InvalidMove")), command);
        }
        foreach (var time in new[] { "-1s", "s", "NaNs", "1e99s", "1ss", "\"0s\"" })
            foreach (var command in new[] { "s a movex f1 ", "spr moveY a -4 ", "a move 2 ", "s a movexy -2 1.5 ", "spr moveXY a 0 0 ", "a movexy 2 1 " })
                Test.Require(Compile(pair + command + time).DiagnosticDetails.Count(d => d.Code.StartsWith("InvalidMove")) == 1, command + time);
        foreach (var cmd in new[] { "s a movexy 1", "s a movexy b2 2", "a movexy 0 NaN", "spr movexy a 1 2 3 4" })
            Test.Require(Compile(pair + cmd).DiagnosticDetails.Count(d => d.Code == "InvalidMoveXY") == 1, cmd);
        Test.Require(ScriptPreprocessorCore.TryReadMoveXY(new[] { "2.25", "-1.5", "0.6s" }, 0,
            out var destX, out var destY, out var rate, out var seconds) &&
            destX == 2.25f && destY == -1.5f && rate == null && seconds == 0.6f, "world XY and duration");
        foreach (var axis in new[] { "moveX a 1", "moveY a 2", "moveXY a 1 2" })
        {
            foreach (var t in new[] { "0", "0.6", "25", "speed 25", "speed 0", "speed -1" })
                Test.Require(!Compile(pair + "spr " + axis + " " + t).DiagnosticDetails.Any(d => d.Code.StartsWith("InvalidMove")), axis + " " + t);
            foreach (var t in new[] { "speed", "speed 0s", "speed NaN", "speed 2 4", "speed \"3\"" })
                Test.Require(Compile(pair + "spr " + axis + " " + t).DiagnosticDetails.Any(d => d.Code.StartsWith("InvalidMove")), axis + " " + t);
        }
        foreach (var (command, expected) in new[] {
            ("spr moveX a 1 25", "25s"), ("spr moveY a 2 0", "0s"), ("spr moveXY a 1 2 6e-1", "6e-1s"),
            ("spr moveY a 1 speed -2", "0.6s"), ("spr moveY a 2 speed 0", "0.6s"), ("spr moveXY a 1 2 speed 25", "25"),
            ("s a moveY 1 0", "0"), ("a moveX 1 2", "2"), ("spr moveX a b2 25", "25"),
            ("spr move a 1 25", "25"), ("spr moveY a 1 -1", "-1"), ("spr moveX a 1 0s", "0s") })
        {
            var input = command.Split(' ');
            var playback = ScriptPreprocessorCore.PlaybackAxisOperands(input);
            Test.Require(playback.Last() == expected && !playback.Contains("speed") && string.Join(" ", input) == command, command);
        }
        foreach (var invalid in new[] { "NaN", "Infinity", "1e50", "0x20" })
            Test.Require(Compile(pair + "spr moveX a " + invalid + " 0").DiagnosticDetails.Any(d => d.Code == "InvalidMoveX"),
                "nonfinite or invalid horizontal coordinate " + invalid);
        var axes = Compile(pair + "at 1 spr moveXY a+b 1 2 speed 4");
        Test.Require(axes.ExpandedLines.Count(x => x.Contains("moveXY")) == 2, "grouped XY speed");
        var entrances = Compile(pair + "show a b");
        Test.Require(entrances.ExpandedLines.SequenceEqual(Compile(pair + "show a\nshow b").ExpandedLines),
            "grouped show must only show its targets, like separate show commands");
        foreach (var command in new[] { "show a b", "show c@f5 b a", "at 0 show a b", "beat:\n  show a b\nend beat" })
        {
            var lines = Compile("load spr c third\n" + pair + command).ExpandedLines;
            Test.Require(lines.Any(s => s.Contains("spr show b")) && !lines.Any(s => s.Contains("spr layout")),
                $"no implicit layout for {command}: {string.Join(" | ", lines)}");
        }
        var layout = Compile(pair + "spr autolayout off\nshow a b\nspr layout 28\nspr autolayout on");
        Test.Require(layout.ExpandedLines.Where(s => s.StartsWith("spr layout") || s.StartsWith("spr autolayout"))
            .SequenceEqual(new[] { "spr autolayout off", "spr layout 28", "spr autolayout on" }),
            "only requested layout commands should run");
        foreach (var motion in new[] { "s a al f5", "spr ar a F5", "a move f5 25", "s a movex f5 25" })
        {
            var start = pair + "s a showD b2\n" + motion + "\n";
            var same = Compile(start + "s b ar f1\na(03, Respond, f5): \"A\"");
            Test.Require(!same.ExpandedLines.Contains("s a pos f5") && same.ExpandedLines.Contains("spr state a 03") &&
                same.ExpandedLines.Contains("spr emo a Respond"), motion + " must survive a matching dialogue slot");
            Test.Require(Compile(start + "a(f4): \"A\"").ExpandedLines.Contains("s a pos f4"), "different dialogue slot");
            Test.Require(Compile(start + "s a pos f5\na: \"A\"").ExpandedLines.Contains("s a pos f5"), "explicit pos wins");
            foreach (var barrier in new[] { "wait 1", "b: \"B\"", "s a pos f2", "s a showD f2", "target resume" })
                Test.Require(Compile(start + barrier + "\na(f5): \"A\"").ExpandedLines.Contains("s a pos f5"),
                    motion + " must not suppress positioning after " + barrier);
        }
        var slideBeat = Compile(pair + "beat:\n  s a al f5\n  a(fr): \"A\"\nend beat");
        Test.Require(!slideBeat.ExpandedLines.Contains("s a pos fr") && slideBeat.Diagnostics.Count == 0,
            "same-beat slide with a matching slot alias");
        foreach (var (show, hideRow, hidesBack) in new[]
        {
            ("s a show f2\ns b show b2", "s front hideD", false),
            ("s a show f2\ns b show b2", "s back hideD", true),
            ("show a@f2 b@B2", "hide all_front", false),
            ("spr show a -2\nspr showD b b1", "spr hide all_back", true),
            ("show a\nb al b3", "s hideD FRONT", false),
            ("a(pos=f2): \"A\"\nb(pos=b2): \"B\"\nb(pos=f4): \"Move\"", "hide front", false),
            ("s b show b2\nchoice:\n- \"A\"\n  s a show f1\n- \"B\"\n  s a show f2\nend choice", "s front hide", false),
            ("s a show f2\ns b show b2\nquestion \"Q\":\n- \"A\":\n  s b pos f1\nend question", "s back hide", true)
        })
        {
            var rows = Compile($"{pair}{show}\n{hideRow}\nb(pos=f3): \"B\"\na(pos=f1): \"A\"");
            var stay = hidesBack ? "a" : "b";
            var slot = hidesBack ? "f1" : "f3";
            Test.Require(rows.Diagnostics.Count == 0 && rows.ExpandedLines.Contains($"s {stay} pos {slot}") &&
                !rows.ExpandedLines.Contains($"spr show {stay} {slot}") &&
                rows.ExpandedLines.Contains(hidesBack ? "spr show b f3" : "spr show a f1"),
                $"{show} / {hideRow}: {string.Join(" | ", rows.ExpandedLines)} {string.Join(" | ", rows.Diagnostics)}");
        }

        var splitRows = Compile(pair + """
            choice:
            - "A"
              s b show b2
            - "B"
              s b show f2
            end choice
            b(pos=f4): "Visible in both"
            hide back
            b(pos=f3): "No longer certain"
            """);
        Test.Require(splitRows.ExpandedLines.Contains("s b pos f4") && splitRows.ExpandedLines.Contains("spr show b f3"),
            "retain visibility across different entrance rows only until a selective hide");

        var speech = Compile("""
            load spr a hero
            load spr b friend
            load voice line line.ogg
            load end
            voice loop
            a(voice=line): "First"
            narrator(voice=line): "Next"
            a+b(voice=line): "Together"
            """);
        Test.Require(speech.ExpandedLines.Where(cmd => cmd.StartsWith("voice play ")).SequenceEqual(
            Enumerable.Repeat("voice play line once", 3)), "dialogue, narration and chorus override voice loop");
        const string depth = "load spr aris aris_spr\nload spr pic hero\nload pic z bg Board layer=fg\nload pic show cover note z=0\nload end\n";
        foreach (var line in new[] { "pic z show 1", "pic z z+show reset", "pic show z 1", "pic \"z\" show 1",
            "spr z aris reset", "spr z aris+pic reset", "pic z 1", "at 0.2 pic z show -10.25" })
            Test.Require(!Compile(depth + line).DiagnosticDetails.Any(d => d.Severity == "Error"), line);
        foreach (var layerArg in new[] { "z=NaN", "z=Infinity", "z=", "z=reset", "layer=1", "z=2.2s" })
            Test.Require(Compile("load pic x cover note " + layerArg + "\nload end").DiagnosticDetails.Any(d => d.Code == "InvalidPictureLoad"), layerArg);
        Test.Require(ScriptPreprocessorCore.TryPicture("pic z show 1", out var layer) && layer.Id == "show" &&
            layer.Action == "z" && layer.Value == 1 && !layer.ResetZ, "picture depth wins over old ID z");
        Test.Require(ScriptPreprocessorCore.TryPicture("pic z x reset", out var restored) && restored.ResetZ, "restore initial layer");
        Test.Require(!ScriptPreprocessorCore.TryPicture("pic z x 1 0", out _) &&
            !ScriptPreprocessorCore.TryPicture("pic z x NaN", out _), "depth has no duration");
        const string pictures = "load spr pic hero\nload pic state cover A.png layer=mg\nload pic move bg B.png layer=fg\nload end\n";
        // Only a complete verb-first form wins. Declaration order cannot change the parse.
        foreach (string loads in new[] { "", "load pic show bg B layer=bg\n", "load pic hide bg A layer=bg\nload pic show bg B layer=bg\n" })
        {
            var command = Compile("load spr pic hero\n" + loads + "load end\npic show hide");
            Test.Require(command.DiagnosticDetails.Any(d => d.Code == "InvalidPicture") == !loads.Contains("load pic hide"), "missing new target must not reverse the command");
        }
        Test.Require(ScriptPreprocessorCore.TryPicture("pic show hide", out var showPic) && showPic.Id == "hide" && showPic.Action == "show", "new picture order");
        Test.Require(ScriptPreprocessorCore.TryPicture("pic move scale 1.2 0.5", out var movePic) && movePic.Id == "scale" && movePic.Action == "move", "move vs scale");
        Test.Require(ScriptPreprocessorCore.TryPicture("pic \"show\" hide", out var oldPic) && oldPic.Id == "show" && oldPic.Action == "hide", "quoted legacy picture");
        var collision = Compile("load spr pic hero\nload pic poster bg A layer=fg\nload pic shakeRandom bg B layer=bg\nload pic trackclear bg C layer=bg\nload end\npic shakeRandom poster 20\nat 1 pic shakeRandom poster 20\npic \"shakeRandom\" show\npic \"trackclear\" show");
        Test.Require(!collision.DiagnosticDetails.Any(d => d.Severity == "Error") && collision.ExpandedLines.Contains("pic shakeRandom poster 20"), "picture before actor validation");
        var slotCases = Compile("load spr aru hero\nload spr \"My Room\" hero\nload end\nspr show aru@f3\nspr showD aru@b2\nspr move aru@f2 0.6s\nat 1 spr pos aru@b1\nspr move \"My Room\" f2 0.5s\nspr show \"My Room\"@b2");
        foreach (var cmd in new[] { "spr show aru f3", "spr showD aru b2", "spr move aru f2 0.6s", "at 1 spr pos aru b1" })
            Test.Require(slotCases.ExpandedLines.Contains(cmd), cmd + ": " + string.Join(" | ", slotCases.ExpandedLines));
        Test.Require(slotCases.ExpandedLines.Contains("spr show \"My Room\" b2"), "external suffix on a quoted target");
        Test.Require(Compile("load end\nspr show \"A`B\"@f3").ExpandedLines.Contains("spr show \"A`B\" f3"), "preserve literal backtick");
        foreach (var unchanged in new[] { "spr show \"aru@f3\"", "spr show \"My Room\" @f3", "spr show aru@f6", "spr move aru@f2 -1s" })
            Test.Require(Compile("load end\n" + unchanged).ExpandedLines.Contains(unchanged), "do not split " + unchanged);
        Test.Require(!slotCases.DiagnosticDetails.Any(d => d.Code.StartsWith("InvalidMove")), "quoted actor movement");
        Test.Require(Compile(pictures + "pic showD f3").DiagnosticDetails.Any(d => d.Code == "InvalidPicture"), "no actor fallback when new picture target is missing");
        var mixedPictures = Compile(pictures + "spr showD pic f3\npic move f2\npic scale move 1.2 0.5\npic \"state\" hide\nat 1 pic move showD\npic: \"Hello\"");
        Test.Require(mixedPictures.ExpandedLines.Contains("spr showD pic f3") && mixedPictures.ExpandedLines.Contains("s pic move f2") &&
            mixedPictures.ExpandedLines.Contains("pic scale move 1.2 0.5") && mixedPictures.ExpandedLines.Contains("pic \"state\" hide") &&
            mixedPictures.ExpandedLines.Contains("at 1 pic move showD") && !mixedPictures.DiagnosticDetails.Any(d => d.Severity == "Error"),
            "picture vs portrait dispatch: " + string.Join(" | ", mixedPictures.ExpandedLines) + string.Join(" | ", mixedPictures.Diagnostics));
        Test.Require(Compile(pictures + "pic state hide").DiagnosticDetails.Any(d => d.Code == "AmbiguousPicture"),
            "overlapping state command must be qualified");
        Test.Require(Compile("load pic A bg a layer=bg\nload pic A cover b layer=fg\npic A showD").DiagnosticDetails
            .Any(d => d.Code == "InvalidPictureLoad"), "duplicate picture ID");
        foreach (var invalidPic in new[] { "show [1,]", "showD 1", "hide -1", "scale NaN", "alpha 1.1", "move 1" })
            Test.Require(Compile("load pic A bg a layer=bg\npic A " + invalidPic).DiagnosticDetails
                .Any(d => d.Code == "InvalidPicture"), "invalid picture " + invalidPic);

        Test.Require(Compile("at -1 bg hide").DiagnosticDetails.Any(d =>
            d.Code == "InvalidDelay" && d.Severity == "Error" && d.SourceLine == 1), "negative at delay");
        var recovered = Compile("""
            beat:
              question "Q":
                - "A"
            end beat
            load spr late hero
            late(pos=f1): "Here"
            jump done
            target done
            """);
        Test.Require(recovered.DiagnosticDetails.Any(d => d.Code == "UnclosedQuestion") &&
            !recovered.DiagnosticDetails.Any(d => d.Code is "UnknownCharacter" or "MissingTarget") &&
            recovered.ExpandedLines.Contains("spr show late f1"), "recover declarations after an unterminated beat question");

        var waited = Compile("""
            beat:
              question "Q":
                - "A":
                  "Answer"
              end question
              wait 1
            end beat
            """);
        Test.Equal(0, waited.Diagnostics.Count, "question and wait");
        Test.Equal(6, waited.ScenarioLines[0].SourceEnd, "direct wait belongs to the question beat");
        foreach (var verb in new[] { "loop", "changetxt" })
        {
            var branch = Compile($"choice:\n- \"A\"\n  {verb}\n- \"B\"\n  \"Other\"\nend choice");
            int pos = branch.ExpandedLines.IndexOf(verb);
            Test.Require(pos >= 0 && pos + 1 < branch.ExpandedLines.Count &&
                branch.ExpandedLines[pos + 1].StartsWith("jump __choice_"), $"bare {verb} must still join");
        }
        Console.WriteLine("Group hide, voice once, negative delay, beat recovery, wait range and choice joins passed.");

        const string source = """
            beat:
              text lang ja
              touch -361 203 300 300.9
            end beat
            touch 361 203 300 300
            target back
            question aris "What `now`?":
              [2] "Second" -> back
              [3] "Third":
                jump back
              [1] "First" -> back
            end question
            question "Again?":
              - "Default"
              [-9223372036854775808] "Minimum" -> back
              [9223372036854775807] "Maximum" -> back
            end question
            """;
        var result = Compile(source);
        Test.Require(result.Diagnostics.Count == 0, string.Join("\n", result.Diagnostics));
        Test.Equal(ScenarioAdvanceOwner.Touch, result.ScenarioLines[0].Owner, "touch beat");
        Test.Equal(2, result.ScenarioLines[0].End, "touch shares stage cues");
        var questions = result.ExpandedLines.Where(s => s.StartsWith("question ")).ToArray();
        Test.Require(CompiledQuestion.TryRead(questions[0], out var first) && first.Id == 7 && first.Character == "aris" &&
            first.Answers.Select(a => a.GroupId).SequenceEqual(new long[] { 2, 3, 1 }) &&
            first.Answers.Select(a => a.Target).SequenceEqual(new[] { "back", "__question_7_opt_9", "back" }), "ordered group targets");
        Test.Require(CompiledQuestion.TryRead(questions[1], out var second) && second.Id == 13 && second.Character.Length == 0 &&
            second.Answers.Select(a => a.GroupId).SequenceEqual(new[] { 1L, long.MinValue, long.MaxValue }), "signed groups");
        int q = result.ExpandedLines.IndexOf(questions[0]);
        Test.Equal("jump __question_7_end", result.ExpandedLines[q + 1], "ordinary successor bypasses inline body");
        Test.Equal(ScenarioAdvanceOwner.Question, result.ScenarioLines[q].Owner, "question owns revisit");
        var doc = AsbBinaryCodec.Read(AsbBinaryCodec.Write(Encoding.UTF8.GetBytes(source), g.Ids.ProfileId, g.Ids.SnapshotId, result));
        Test.Require(doc.Script.ScenarioLines.SequenceEqual(result.ScenarioLines) &&
            doc.Script.ExpandedLines.SequenceEqual(result.ExpandedLines), "compiled touch/question round trip");
        Test.Equal(8, doc.Strings.Count, "only titles and answers enter STRT");
        var pack = AsstStringTableCodec.Export(doc, "en");
        ulong Id(string s) => AsbText.Id(AsbText.Canonical(s));
        pack.Entries[Id("What `now`?")] = "New title";
        pack.Entries[Id("Second")] = "A `literal`";
        pack.Entries.Remove(Id("Third"));
        var translated = AsstStringTableCodec.Apply(doc, AsstStringTableCodec.Read(AsstStringTableCodec.Write(pack)));
        Test.Require(translated.Fields[q].SequenceEqual(new[] { "New title", "A `literal`", "Third", "First" }), "atomic title, options and fallback");
        Test.Equal(Id("Third"), translated.MissingIds.Single().Id, "missing option key");
        var mixed = "\uFEFF" + source.Replace("\r\n","\n").Replace("end beat\n","end beat\r\n") + "\r";
        var tree = ScriptCstDocument.Parse(mixed);
        Test.Equal(mixed, tree.ToOriginalText(), "BOM and mixed EOL roundtrip");
        Test.Equal(CstNodeKind.Touch, tree.Nodes[1].Kind, "touch CST");
        var block = tree.Nodes.First(n => n.Kind == CstNodeKind.QuestionBlock);
        Test.Require(block.Children.Take(3).Select(n => n.GroupId).SequenceEqual(new long?[] { 2, 3, 1 }), "ordered CST");
        var option = block.Children[0];
        var edit = ScriptNodeEditor.ComputeNodeEdit(mixed, option.ContentSpan, option.Kind, "[5] \"New\" -> back");
        Test.Equal(NodeEditStatus.Ok, edit.Status, "surgical option edit");
        Test.Equal(mixed.Replace("[2] \"Second\" -> back", "[5] \"New\" -> back"), edit.UpdatedText, "UTF-16 span");
        string formatted = ScriptFormatter.Format(mixed);
        Test.Equal(formatted, ScriptFormatter.Format(formatted), "question format idempotence");
        var empty = Compile("question \"Empty?\":\nend question");
        Test.Require(empty.Diagnostics.Count == 0 && CompiledQuestion.TryRead(empty.ExpandedLines.Single(), out var emptyQuestion) &&
            emptyQuestion.Answers.Count == 0, "empty question preserves the ordinary successor");
        var legacy = Compile("touch 0 0 1 1");
        legacy.ExpandedLines[0] = "touch 0 NaN 1 1";
        var malformed = AsbBinaryCodec.Write([], g.Ids.ProfileId, g.Ids.SnapshotId, legacy);
        try
        {
            AsbBinaryCodec.Read(malformed);
            throw new Exception("Legacy invalid touch would block the row.");
        }
        catch (InvalidDataException ex) when (ex.Message.Contains("Source line 1")) { }
        foreach (string bad in new[] { "touch 1 2 3", "touch nan 0 2 2", "touch 0 0 Infinity 1", "touch 0 0 2 3 4" })
            Test.Require(Compile("beat:\n" + bad + "\nend beat").Diagnostics.Single().Contains("L2"), bad);
        foreach (var bad in new[] { "touch 0 0 1 1\nnext", "touch 0 0 1 1\nquestion \"Q\":\nend question" })
            Test.Require(Compile("beat:\n" + bad + "\nend beat").Diagnostics.Any(d => d.Contains("conflicts")), "single owner");
        foreach (var bad in new[] { "[9223372036854775808] \"X\"", "[2] \"X\"\n[2] \"Y\"", "[3] \"X\" ->", "bad" })
            Test.Require(Compile("question \"Q\":\n" + bad + "\nend question").Diagnostics.Count > 0, bad);
        var nested = Compile("beat:\ntext lang ja\nquestion \"Q\":\n- \"A\":\nchoice:\n- \"B\"\nwait 1\nend choice\nend question\nend beat");
        Test.Require(nested.Diagnostics.Count == 0 && nested.ScenarioLines[0].Owner == ScenarioAdvanceOwner.Question &&
            nested.ScenarioLines[0].End == 2 && nested.ExpandedLines.Any(s => s.StartsWith("button ")), "nested inline branch outside beat");

        // Regression tests for BOM first-line, amb load, end clear branch join, missing question/loop targets, reserved beat/delayed choice, and nesting depth guard.
        var bomChar = Compile("\uFEFFchar aris \"爱丽丝\" \"游戏开发部\" spr=aris_spr\nload end\nshow aris@f3\naris: \"hi\"");
        Test.Require(!bomChar.DiagnosticDetails.Any(d => d.Code == "UnknownCharacter"), "UTF-8 BOM first-line char should register");
        var bomBeat = Compile("\uFEFFbeat:\n  wait 1\nend beat");
        Test.Equal(0, bomBeat.Diagnostics.Count, "UTF-8 BOM first-line beat should parse cleanly");

        var ambLoad = Compile("amb load rain rain_loop.ogg\namb play rain");
        Test.Require(ambLoad.ExpandedLines.Contains("amb load rain rain_loop.ogg"), "amb load must stay intact");
        Test.Require(!ambLoad.ExpandedLines.Any(s => s.StartsWith("amb play load ", StringComparison.OrdinalIgnoreCase)), "amb load must not rewrite to amb play load");
        Test.Require(!ambLoad.ImplicitPreloadCommands.Any(s => s.Contains("load.ogg", StringComparison.OrdinalIgnoreCase)), "amb load must not emit bogus load.ogg");

        var endClearChoice = Compile("choice:\n- \"A\"\n  end clear\n- \"B\"\n  \"B text\"\nend choice");
        int endClearIdx = endClearChoice.ExpandedLines.IndexOf("end clear");
        Test.Require(endClearIdx >= 0 && endClearIdx + 1 < endClearChoice.ExpandedLines.Count &&
            endClearChoice.ExpandedLines[endClearIdx + 1].StartsWith("jump __choice_", StringComparison.OrdinalIgnoreCase),
            "choice branch ending with end clear must still emit join jump");

        var endClearQuestion = Compile("question \"Q\":\n- \"A\":\n  end clear\n- \"B\":\n  \"B text\"\nend question");
        int qEndClearIdx = endClearQuestion.ExpandedLines.IndexOf("end clear");
        Test.Require(qEndClearIdx >= 0 && qEndClearIdx + 1 < endClearQuestion.ExpandedLines.Count &&
            endClearQuestion.ExpandedLines[qEndClearIdx + 1].StartsWith("jump __question_", StringComparison.OrdinalIgnoreCase),
            "question branch ending with end clear must still emit join jump");

        const string original = "\uFEFFtarget  first\n// test\n\nchoice:\n- \"A\":\n  target inA\n- \"B\":\n  wait 0\nend choice\n" +
            "question \"Q\":\n- \"A\":\n  wait 0\nend question\nsensei: \"yes\"\ntarget __choice_1_end\ntarget Old\nTARGET\tOLD\ntargets\njump absent";
        var labels = ScriptPreprocessorCore.ProcessDetailed(
            CompilerService.Split(original + "\ntargets extra", "normal"), g.Capabilities, g.Catalog, g.Resolver, validateReferences: true);
        var destinations = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int pc = 0; pc < labels.ExpandedLines.Count; pc++)
        {
            var line = labels.ExpandedLines[pc].Trim();
            if (line.StartsWith("target ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("target\t", StringComparison.OrdinalIgnoreCase))
                destinations[line.Substring(7).Trim()] = pc;
        }
        var effective = ScriptPreprocessorCore.AuthorTargets(original.Split('\n'), labels.ExpandedLines,
            labels.ExpandedToSourceLine, destinations.Values.Reverse());
        Test.Require(destinations.Count > 4 && effective.Select(t => (t.Key, t.Value)).SequenceEqual(
            new[] { ("first", 1), ("inA", 6), ("__choice_1_end", 15), ("OLD", 17) }), "targets: only live source labels in source order");
        Test.Require(!labels.DiagnosticDetails.Any(d => d.Code == "UnknownCommand" && d.SourceLine == 18) &&
            labels.DiagnosticDetails.Any(d => d.Code == "UnknownCommand" && d.SourceLine == 20) &&
            labels.DiagnosticDetails.Any(d => d.Code == "DuplicateTarget" && d.SourceLine == 17) &&
            labels.DiagnosticDetails.Any(d => d.Code == "MissingTarget" && d.SourceLine == 19), "targets diagnostics");
        Test.Require(ScriptPreprocessorCore.AuthorTargets(null, labels.ExpandedLines, labels.ExpandedToSourceLine, destinations.Values).Count == 0 &&
            ScriptPreprocessorCore.AuthorTargets(original.Split('\n'), labels.ExpandedLines, new[] { 0, 100 }, destinations.Values).Count == 0,
            "targets: no invented source lines");
        const string actorSource = "load spr actorId aris_spr\nload end\nactorId showD f3\nactorId: \"hi\"\ntargets";
        var targetsActor = Compile(actorSource.Replace("actorId", "targets"));
        Test.Require(targetsActor.ExpandedLines.Contains("targets") &&
            targetsActor.ExpandedLines.SequenceEqual(Compile(actorSource).ExpandedLines.Select(line => line.Replace("actorId", "targets"))),
            "targets is only a standalone command");

        foreach (var transfer in new[] { "script switch arc/a", "SCRIPT\tSWITCH \"arc b/next.txt\"", "script switch arc/a.txt.txt" })
        {
            Test.Require(ScenarioAdvanceRules.TrySwitchPath(transfer, out var path) && path.StartsWith("arc"), transfer);
            var flow = ScriptPreprocessorCore.ProcessDetailed(new[] { transfer }, g.Capabilities, g.Catalog, g.Resolver, validateReferences: true);
            Test.Require(flow.DiagnosticDetails.Count == 0 && flow.ExpandedLines.Single() == transfer, "switch " + transfer);
            Test.Require(Compile("beat:\n " + transfer + "\nend beat").DiagnosticDetails.Any(d => d.Code == "ReservedBeatCommand"), "beat switch");
        }
        foreach (var invalid in new[] { "script switch", "script switch ../a", "script switch a b", "script switch \"a", "script switch D:/a", "script switch //a" })
            Test.Require(Compile(invalid).DiagnosticDetails.Any(d => d.Code == "InvalidScriptSwitch"), invalid);
        Test.Require(!ScenarioAdvanceRules.IsScriptSwitch("script show f3") && !ScenarioAdvanceRules.IsScriptSwitch("script: hello") &&
            !ScenarioAdvanceRules.IsScriptSwitch("script switcher a"), "literal script switch head only");

        var missingQ = Compile("question \"Q\":\n[1] \"A\" -> no_such_target\nend question");
        Test.Require(missingQ.DiagnosticDetails.Any(d => d.Code == "MissingTarget" && d.Key == "no_such_target" && d.SourceLine == 2),
            "question missing target warning should report exact option source line");
        var missingLoop = Compile("loop no_such_loop");
        Test.Require(missingLoop.DiagnosticDetails.Any(d => d.Code == "MissingTarget" && d.Key == "no_such_loop"), "loop missing target warning");
        var validBookmarkLoop = Compile("bookmark bm1\nloop bm1");
        Test.Require(!validBookmarkLoop.DiagnosticDetails.Any(d => d.Code == "MissingTarget"), "loop to bookmark must be valid");

        var beatChoiceHl = Compile("beat:\n  choice(highlight=1):\nend beat");
        Test.Require(beatChoiceHl.DiagnosticDetails.Any(d => d.Severity == "Error" && d.Code == "ReservedBeatCommand"), "beat choice(highlight=1) must error");
        var delayedChoice = Compile("at 0.5 choice:");
        Test.Require(delayedChoice.DiagnosticDetails.Any(d => d.Severity == "Error" && d.Code == "ForbiddenDelayedCommand"), "delayed choice must error");
        var beatAmbLoad = Compile("beat:\n  amb load rain rain.ogg\nend beat");
        Test.Require(beatAmbLoad.DiagnosticDetails.Any(d => d.Severity == "Error" && d.Code == "ReservedBeatCommand"), "beat amb load must error");
        var delayedAmbLoad = Compile("at 0.5 ambience load rain rain.ogg");
        Test.Require(delayedAmbLoad.DiagnosticDetails.Any(d => d.Severity == "Error" && d.Code == "ForbiddenDelayedCommand"), "delayed ambience load must error");

        var ambienceForward = Compile("amb play rain\nambience load rain rain_heavy.ogg");
        Test.Require(!ambienceForward.ImplicitPreloadCommands.Any(s => s.Contains("rain.ogg", StringComparison.OrdinalIgnoreCase)),
            "ambience load forward declaration must suppress implicit amb preload");

        var beatQuestionLoad = Compile("beat:\n  question \"Choose\":\n    - [1] \"Enter\"\n      load spr aris aris_spr\n      aris(01, Heart, pos=f3): \"Hello!\"\n      spr show aris f3\n  end question\nend beat");
        Test.Require(!beatQuestionLoad.DiagnosticDetails.Any(d => d.Code == "UnknownCharacter"),
            "explicit load inside beat > question branch must register");
        Test.Require(beatQuestionLoad.ExpandedLines.Any(s => s.StartsWith("th aris ", StringComparison.OrdinalIgnoreCase)),
            "dialogue inside beat > question branch with explicit load must preserve spr highlight");

        // ScriptFormatter: indent cap prevents O(N^2) blowup & BOM first line strips leading spaces on block openers.
        var bomFormatted = ScriptFormatter.Format("\uFEFF  beat:\n  wait 1\n  end beat\n");
        Test.Equal("\uFEFFbeat:\n  wait 1\nend beat\n", bomFormatted, "BOM first-line block opener formatting");
        var deepBeats = string.Concat(Enumerable.Repeat("beat:\n", 5000));
        var formattedDeep = ScriptFormatter.Format(deepBeats);
        Test.Require(formattedDeep.Length < 3_000_000, "deep unclosed beat formatting must stay bounded");

        // AsbText linear regex check (no quadratic backtracking on spaces after <br).
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _ = AsbText.Canonical("<br" + new string(' ', 25000) + "!");
        sw.Stop();
        Test.Require(sw.ElapsedMilliseconds < 200, $"AsbText <br regex took too long: {sw.ElapsedMilliseconds}ms");

        // Blank workspace without Data/ must scan cleanly (and still pick up Extra/).
        var blankWs = Directory.CreateTempSubdirectory("aris-blank-ws-");
        try
        {
            var extraBg = Directory.CreateDirectory(Path.Combine(blankWs.FullName, "Extra", "Image", "Background"));
            File.WriteAllBytes(Path.Combine(extraBg.FullName, "custom_room.jpg"), []);
            var scanned = MediaDirectory.Scan(Path.Combine(blankWs.FullName, "Data"), null);
            Test.Require(scanned[AssetFolder.Background].Contains("Extra/Image/Background/custom_room.jpg"),
                "blank workspace without Data/ should still scan Extra/");
        }
        finally { blankWs.Delete(true); }

        var deepSb = new System.Text.StringBuilder();
        for (int d = 0; d < 260; d++) deepSb.Append("choice:\n- \"x\"\n");
        deepSb.Append("\"leaf\"\n");
        for (int d = 0; d < 260; d++) deepSb.Append("end choice\n");
        var deepRes = Compile(deepSb.ToString());
        Test.Require(deepRes.DiagnosticDetails.Any(d => d.Severity == "Error" && d.Code == "NestingDepthExceeded"), "excessive choice nesting must fail gracefully");

        // AS-P1-02: ShownSprIds must isolate across choice/question branches and reset on foreground L2D entry.
        var choiceShown = Compile("""
            char aris "爱丽丝" "游戏开发部" spr=aris_spr
            choice:
              - "A":
                show aris@f3
                aris: "A"
              - "B":
                aris(pos=f3): "B"
              - "C":
                "No aris here"
            end choice
            aris(pos=f3): "After"
            """);
        Test.Require(choiceShown.Diagnostics.Count == 0, "choice ShownSprIds diagnostics");
        Test.Require(choiceShown.ExpandedLines.Count(s => s == "spr show aris f3") == 3 &&
            !choiceShown.ExpandedLines.Contains("s aris pos f3"),
            "sibling choice branch and partial-merge join must emit spr show: " + string.Join(" | ", choiceShown.ExpandedLines));

        var l2dShown = Compile("""
            char aris "爱丽丝" "游戏开发部" spr=aris_spr
            show aris@f3
            l2d show memory
            l2d hide memory
            aris(pos=f3): "Back"
            """);
        Test.Require(l2dShown.ExpandedLines.Contains("spr show aris f3") &&
            !l2dShown.ExpandedLines.Contains("s aris pos f3"),
            "foreground l2d show must reset ShownSprIds: " + string.Join(" | ", l2dShown.ExpandedLines));

        var l2dBgShown = Compile("""
            char aris "爱丽丝" "游戏开发部" spr=aris_spr
            show aris@f3
            l2d show memory bg
            aris(pos=f2): "Still visible"
            """);
        Test.Require(l2dBgShown.ExpandedLines.Contains("s aris pos f2"),
            "l2d bg preset must preserve ShownSprIds");

        // AS-P2-01: beat wrapping question keeps outer beat SourceEnd tight to emitted beat lines.
        var beatQRange = Compile("""
            beat:
              bg set club 0
              question "Q":
                - "A":
                  "Answer A"
              end question
            end beat
            """);
        Test.Require(beatQRange.ScenarioLines[0].SourceEnd <= 3,
            $"beat > question outer SourceEnd should not swallow branch lines (got {beatQRange.ScenarioLines[0].SourceEnd})");

        // AS-P2-02: [speaker]: "..." inside question branch must not be misparsed as option header.
        var qBracket = Compile("""
            question "调查哪里？":
              - "广播室":
                [广播]: "请各位同学集合。"
                "声音从走廊传来。"
            end question
            """);
        Test.Require(qBracket.Diagnostics.Count == 0, "bracket speaker inside question branch: " + string.Join("; ", qBracket.Diagnostics));
        Test.Require(qBracket.ExpandedLines.Any(s => s.Contains("[广播]")), "bracket speaker emitted inside question");

        // AS-P2-03: loop at end of choice branch is terminal (no dead jump emitted).
        var loopBranch = Compile("""
            bookmark retry
            choice:
              - "Again":
                loop retry
              - "Next":
                "Continue"
            end choice
            """);
        int loopIdx = loopBranch.ExpandedLines.IndexOf("loop retry");
        Test.Require(loopIdx >= 0 && !loopBranch.ExpandedLines[loopIdx + 1].StartsWith("jump __choice_"),
            "terminal loop branch must not emit trailing jump");

        // AS-P2-04: trailing key=value modifiers must not double-unquote escaped quotes or turn \\n into <br>.
        var trailingQuote = Compile("""
            char aris "爱丽丝" "游戏开发部" spr=aris_spr
            aris: "尾随" name="\"勇者\" 爱丽丝"
            aris: "换行" name="A\\nB"
            """);
        Test.Require(trailingQuote.ExpandedLines.Any(s => s.Contains("`\"勇者\" 爱丽丝`")),
            "trailing name with escaped quotes must not truncate: " + string.Join(" | ", trailingQuote.ExpandedLines));
        Test.Require(trailingQuote.ExpandedLines.Any(s => s.Contains("`A\\nB`")),
            "trailing escaped backslash-n must stay literal");

        // AS-P2-05: standalone CR line endings produce consistent lines across normal and hotPreview.
        var crNormal = ScriptPreprocessorCore.ProcessDetailed(CompilerService.Split("// 注释\rwait 1\r", "normal"), g.Capabilities, g.Catalog, g.Resolver);
        var crHot = ScriptPreprocessorCore.ProcessDetailed(CompilerService.Split("// 注释\rwait 1\r", "hotPreview"), g.Capabilities, g.Catalog, g.Resolver);
        Test.Equal(crHot.ExpandedLines.Count, crNormal.ExpandedLines.Count, "standalone CR normal vs hotPreview");
        Test.Require(crNormal.ExpandedLines.Contains("wait 1"), "standalone CR must not swallow command after comment");

        // AS-P3-01: nextepisode bg= with spaces preserves quoting.
        var neSpace = Compile("nextepisode \"第2话\" \"标题\" bg=\"My Room.jpg\"");
        Test.Require(neSpace.ExpandedLines.Any(s => s.Contains("bg=\"My Room.jpg\"")),
            "nextepisode bg= with spaces must stay quoted");

        // AS-P3-02: nextepisode without positional title also preserves quoted bg= with spaces.
        var neNoTitle = Compile("nextepisode bg=\"My Room.jpg\"");
        Test.Require(neNoTitle.ExpandedLines.Any(s => s.Contains("bg=\"My Room.jpg\"")),
            "titleless nextepisode bg= with spaces must stay quoted: " + string.Join(" | ", neNoTitle.ExpandedLines));

        foreach (var entrance in new[] { "s b show f2", "spr showD b F2", "b al f2", "s b show b1\ns b slot f2" })
        {
            var swap = Compile(pair + $"s a show f2\n{entrance}\na(pos=f3): \"Back\"");
            Test.Require(swap.ExpandedLines.Contains("spr show a f3"), "same-slot swap: " + entrance);
        }
        var overlap = Compile(pair + "s a show 0\ns b show 0\na(pos=f3): \"Still here\"");
        Test.Require(overlap.ExpandedLines.Contains("s a pos f3"), "free positions permit overlap");

        foreach (var side in new[] { "L", "R", "Left", "Right" })
        foreach (var suffix in new[] { "", "Keep", "Auto", " auto", " keep" })
        {
            var action = "falldown" + side + suffix;
            var fall = Compile(pair + $"s a show f2\ns a {action}\na(pos=f3): \"Back\"");
            var disappears = suffix.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase);
            Test.Require(fall.ExpandedLines.Contains(disappears ? "spr show a f3" : "s a pos f3"),
                action + " stage state: " + string.Join(" | ", fall.ExpandedLines));
        }
        Test.Equal(0.5f, ScriptPreprocessorCore.BgmDownSeconds(new[] { "bgm", "down" }), "default mute fade");
        Test.Equal(0.15f, ScriptPreprocessorCore.BgmDownSeconds(new[] { "bgm", "down", "0.15" }), "custom mute fade");
        Test.Equal(0f, ScriptPreprocessorCore.BgmDownSeconds(new[] { "bgm", "down", "0" }), "instant mute");
        Test.Equal(0.015f, ScenarioAdvanceRules.NormalizeZmcDuration(15, true), "short semicolon move");
        Test.Equal(0.03f, ScenarioAdvanceRules.NormalizeZmcDuration(30, true), "30 ms move");
        Test.Equal(60f, ScenarioAdvanceRules.NormalizeZmcDuration(60, false), "space duration in seconds");
        foreach (var entrance in new[] { "show", "showd", "ar", "al", "slot" })
        {
            var order = ScenarioAdvanceRules.PortraitOrder(10, 16, new()
            {
                (10, "a", "jump", 2, false), (11, "b", "emo", 2, false), (12, "a", "state", 2, false),
                (13, "a", "signal", 2, false), (15, "a", entrance, 2, false)
            });
            Test.Require(order.SequenceEqual(new[] { 15, 11, 10, 12, 14, 13 }), entrance + " before same-beat controls");
        }
        Test.Require(ScenarioAdvanceRules.PortraitOrder(0, 3, new()
        {
            (0, "a", "jump", 2, false), (1, "a", "hide", 2, false), (2, "a", "show", 2, false)
        }) == null, "do not reorder across removal");

        foreach (var barrier in new[] { (1, "all", "hided", 255, true), (1, "front", "hide", 31, true),
                                          (1, "b", "showd", 2, false), (1, "b", "slot", 2, false) })
            Test.Require(ScenarioAdvanceRules.PortraitOrder(0, 3, new()
                { (0, "a", "jump", 2, false), barrier, (2, "a", "showd", 2, false) }) == null,
                "respect portrait barrier " + barrier);
        Test.Require(ScenarioAdvanceRules.PortraitOrder(0, 4, new()
            { (0, "a", "jump", 2, false), (1, "back", "hide", 224, true),
              (2, "b", "show", 4, false), (3, "a", "showd", 2, false) })
            .SequenceEqual(new[] { 3, 1, 2, 0 }), "unrelated slots and groups do not block ordering");

        Test.Require(ScenarioAdvanceRules.PortraitOrder(0, 4, new()
            { (0, "a", "showd", 2, false), (1, "a", "jump", 2, false),
              (2, "front", "hided", 287, true), (3, "a", "showd", 2 | 32, false) }) == null,
            "the previous row is also affected by a group hide during a rebind");

        var cast = Compile(pair + "at 1 spr showD a@f1+b@b2\nspr move a@f3+b@f4 0.6s\nspr hl a+b 0.41 0.3");
        Test.Require(cast.Diagnostics.Count == 0 && cast.ExpandedLines.TakeLast(6).SequenceEqual(new[] {
            "at 1 spr showD a f1", "at 1 spr showD b b2", "spr move a f3 0.6s", "spr move b f4 0.6s",
            "spr hl a 0.41 0.3", "spr hl b 0.41 0.3" }), "one record, ordered targets and shared timing");
        foreach (var bad in new[] { "a+", "a++b", "a+b@f9", "a+A", "a+missing", "a+front" })
        {
            var rejected = Compile(pair + "spr show " + bad);
            Test.Require(rejected.Diagnostics.Count > 0 && !rejected.ExpandedLines.Any(l => l.StartsWith("spr show ")),
                "reject entire target list " + bad);
        }

        void CheckVisibility(string commands, bool visible)
        {
            // Probe an unrelated slot so a matching move cannot elide the pos.
            var result = Compile(pair + commands + "\na(pos=b3): \"After\"");
            Test.Require(result.Diagnostics.Count == 0 &&
                result.ExpandedLines.Contains(visible ? "s a pos b3" : "spr show a b3"),
                commands + " -> " + string.Join(" | ", result.ExpandedLines) + string.Join(" | ", result.Diagnostics));
        }
        var boundMoves = Compile(pair + "spr move A@f2 0\nat 1 spr move a@b2+b@b3 0.6 keep\nspr move a@f3\nspr move b@f4 -2");
        foreach (var cmd in new[] { "spr move a@f2 0", "at 1 spr move a@b2 0.6 keep", "at 1 spr move b@b3 0.6 keep",
            "spr move a@f3", "spr move b f4 -2" })
            Test.Require(boundMoves.ExpandedLines.Contains(cmd) && boundMoves.Diagnostics.Count == 0,
                cmd + " -> " + string.Join(" | ", boundMoves.ExpandedLines) + string.Join(" | ", boundMoves.Diagnostics));
        var quotedMove = Compile("load spr \"My Room\" hero\nload end\nspr move \"My Room\"@f3 0.6 keep");
        Test.Require(quotedMove.Diagnostics.Count == 0 && quotedMove.ExpandedLines.Contains("spr move \"My Room\"@f3 0.6 keep"), "quoted slot move");
        foreach (var tail in new[] { "keep", "0s keep", "-1 keep", "0 Keep", "0 keep more", "\"0\" keep" })
            Test.Require(Compile(pair + "spr move a@b1+b@b2 " + tail).DiagnosticDetails.Any(d => d.Code == "InvalidTargetList"), tail);
        foreach (var tail in new[] { "", " 0", " 0.6", " 0 keep", " 0.6 keep" })
        {
            var cross = "s a showD b1\nspr move a@f2" + tail;
            CheckVisibility(cross + "\nspr hideD front", false);
            CheckVisibility(cross + "\nspr hideD back", true);
            CheckVisibility(cross + "\ns b showD b1\nspr hideD front", false);
            CheckVisibility(cross + "\ns a showD b2\nspr hideD front", true);
            CheckVisibility(cross + "\nspr move a@b1 0 keep\nspr hideD back", false);
        }
        foreach (var legacySlot in new[] { "spr move a@f2 0.6s", "spr move a@f2 -2", "spr move a f2 25", "s a move f2 25", "a move f2 25", "spr moveX a@f2 1s" })
            CheckVisibility("s a showD b1\n" + legacySlot + "\nspr hideD front", true);
        CheckVisibility("s a showD b1\nat 0.3 spr move a@f2 0.6 keep\nwait 0.1\nspr hideD front", true);
        CheckVisibility("s a showD b1\nat 0.3 spr move a@f2 0.6 keep\nwait 0.4\nspr hideD front", false);
        foreach (var moveFirst in new[] { true, false })
        foreach (var group in new[] { "front", "back" })
        {
            var move = "at 0.3 spr move a@f2 0";
            var branchA = moveFirst ? move : "wait 0.1";
            var branchB = moveFirst ? "wait 0.1" : move;
            CheckVisibility($"s a showD b1\nchoice:\n  - \"A\":\n    {branchA}\n  - \"B\":\n    {branchB}\nend choice\nwait 1\nspr hideD {group}", false);
        }
        foreach (var prefix in new[] { "", "at 0 ", "delay 0 at 0 " })
        {
            CheckVisibility($"s a showD b1\n{prefix}spr move a@f2 0 keep\nspr hideD front", false);
            var repeated = Compile(pair + $"s a showD b1\n{prefix}spr move a@f2 0.6\na(pos=f2): \"Same\"");
            Test.Require(!repeated.ExpandedLines.Contains("s a pos f2"), "redundant pos after " + prefix);
        }
        CheckVisibility("s a showD b1\nat 0.2 delay 0.6 spr move a@f2 0\nwait 0.3\nspr hideD front", true);
        CheckVisibility("s a showD b1\nat 0.2 delay 0.6 spr move a@f2 0\nwait 1\nspr hideD front", false);
        CheckVisibility("s a showD b1\nat 0.3 spr move a@f2 0\nwait 0.1\nwait 0.2\nspr hideD front", false);
        foreach (var hideCommand in new[] { "s hideD front", "s front hideD", "spr hideD front" })
        {
            var filler = string.Concat(Enumerable.Repeat("at 0.2 spr move b@b2 0\n", 18));
            CheckVisibility("s a showD b1\nat 0.2 spr move a@f2 0\n" + filler + "at 0.2 " + hideCommand + "\nwait 1", false);
            CheckVisibility("s a showD b1\nat 0.2 " + hideCommand + "\n" + filler + "at 0.2 spr move a@f2 0\nwait 1", true);
        }
        foreach (var unrelated in new[] { "// spr move a@b2 0", "spr moveX a@f2 1s", "spr move a@b2 1s" })
            CheckVisibility("s a showD f1\nat 1 spr hideD front\nwait 0.1\n" + unrelated, false);
        CheckVisibility("s a showD b1\nat 0.1 spr move a@f2 0\nat 0.2 spr showD a@b1\nwait 1\nspr hideD back", false);
        CheckVisibility("s a showD b1\nchoice:\n  - \"A\":\n    at 0.1 spr move b@b2 0\n    at 0.2 spr move a@f2 0\n  - \"B\":\n    at 0.2 spr move a@f2 0\nend choice\nwait 1\nspr hideD back", true);
        CheckVisibility("s a showD b1\nspr move a@f2 0\ns b showD b1\nspr hideD front\ns a showD\nspr hideD front", false);
        CheckVisibility("s a showD b1\nat 0.2 spr hideD front\nat 0.1 spr move a@f2+b@f3 0\nwait 1", false);
        CheckVisibility("s a showD b1\nat 0.2 spr showD a@b1\nwait 0.05\nspr move a@f2 0\nwait 1\nspr hideD back", false);
        foreach (var suffix in new[] { "", ":" })
            CheckVisibility($"s a showD f1\nchoice:\n- \"A\"{suffix}\n  at 1 spr hideD front\n- \"B\"{suffix}\n  spr move b@b2 0\nend choice\nwait 0.1", false);
        foreach (var commonFirst in new[] { true, false })
        {
            var common = "at 0.2 spr move a@f2 0";
            var both = "at 0.2 spr move b@b2 0\n    " + common;
            CheckVisibility($"s a showD b1\nchoice:\n  - \"A\":\n    {(commonFirst ? common : both)}\n  - \"B\":\n    {(commonFirst ? both : common)}\nend choice\nwait 1\nspr hideD back", true);
        }
        foreach (var reverse in new[] { false, true })
        {
            var one = "at 0.2 spr move a@f2 0";
            var two = "at 0.2 spr move b@b2 0";
            var sequenceA = one + "\n    " + two;
            var sequenceB = two + "\n    " + one;
            CheckVisibility($"s a showD b1\ns b showD f4\nchoice:\n  - \"A\":\n    {(reverse ? sequenceB : sequenceA)}\n  - \"B\":\n    {(reverse ? sequenceA : sequenceB)}\nend choice\nwait 1\nspr hideD back", true);
            var hideBack = "at 0.2 spr hideD back";
            var bFirst = "at 0.2 spr move b@f3 0\n    ";
            var early = bFirst + one + "\n    " + hideBack;
            var late = bFirst + hideBack + "\n    " + one;
            var crossing = $"s a showD b1\ns b showD b2\nchoice:\n  - \"A\":\n    {(reverse ? late : early)}\n  - \"B\":\n    {(reverse ? early : late)}\nend choice\nwait 1";
            var bothVisible = Compile(pair + crossing + "\nb(pos=b3): \"After\"");
            Test.Require(bothVisible.Diagnostics.Count == 0 && bothVisible.ExpandedLines.Contains("s b pos b3"),
                "both alternatives move b before hide: " + string.Join(" | ", bothVisible.ExpandedLines));
            CheckVisibility(crossing, false);
            foreach (var startB in new[] { "spr move b@f3 0", "at 0.1 spr move b@f3 0" })
            {
                var alreadyMoved = early.Replace("at 0.2 spr move b@f3 0", startB);
                var mixedRows = $"s a showD b1\ns b showD b2\nchoice:\n  - \"A\":\n    {(reverse ? late : alreadyMoved)}\n  - \"B\":\n    {(reverse ? alreadyMoved : late)}\nend choice\nwait 1\nb(pos=b3): \"After\"";
                var replay = Compile(pair + mixedRows);
                Test.Require(replay.Diagnostics.Count == 0 && replay.ExpandedLines.Contains("s b pos b3"),
                    "path-specific move before hide: " + string.Join(" | ", replay.ExpandedLines));
            }
            var delayedFront = "at 0.5 spr hideD front";
            var skip = "wait 0.1";
            CheckVisibility($"s a showD b1\nchoice:\n  - \"A\":\n    {(reverse ? delayedFront : skip)}\n  - \"B\":\n    {(reverse ? skip : delayedFront)}\nend choice\nspr move a@f2 0\nwait 1", false);
        }
        var repeatedChoice = "choice:\n  - \"A\":\n    at 1 spr move a@f2 0\n  - \"B\":\n    at 1 spr move a@b2 0\nend choice\n";
        foreach (var count in new[] { 8, 10, 12, 64 })
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var alloc = GC.GetAllocatedBytesForCurrentThread();
            CheckVisibility("s a showD b1\n" + string.Concat(Enumerable.Repeat(repeatedChoice, count)) +
                "wait 1\nspr hideD back", false);
            Console.WriteLine($"Row choices {count}: {timer.ElapsedMilliseconds} ms, {GC.GetAllocatedBytesForCurrentThread() - alloc} bytes allocated");
        }
        foreach (var laterSlot in new[] { "f3", "b3" })
        {
            var waitBoth = repeatedChoice.Replace("a@f2 0", "a@f2 0\n    at 2 spr move b@f3 0")
                .Replace("a@b2 0", $"a@b2 0\n    at 2 spr move b@{laterSlot} 0");
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var alloc = GC.GetAllocatedBytesForCurrentThread();
            CheckVisibility("s a showD b1\ns b showD b2\n" + string.Concat(Enumerable.Repeat(waitBoth, 64)) +
                "wait 2\nspr hideD back", false);
            Console.WriteLine($"Two times {laterSlot}: {timer.ElapsedMilliseconds} ms, {GC.GetAllocatedBytesForCurrentThread() - alloc} bytes allocated");
        }
        CheckVisibility("at 0.1 s a showD b1\nspr hideD back\nwait 0.2\nat 0.2 spr move a@f2 0\nwait 1", true);
        var swapMoves = repeatedChoice.Replace("a@f2 0", "a@f2 0\n    at 2 spr move b@f3 0")
            .Replace("a@b2 0", "a@b2 0\n    at 2 spr move b@b3 0");
        var alternate = swapMoves.Replace(" a@", " c@").Replace(" b@", " a@").Replace(" c@", " b@");
        var started = System.Diagnostics.Stopwatch.StartNew();
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        CheckVisibility("s a showD b1\ns b showD b2\n" + string.Concat(Enumerable.Repeat(swapMoves + alternate, 32)) +
            "wait 2\nspr hideD back", false);
        Console.WriteLine($"Alternating: {started.ElapsedMilliseconds} ms, {GC.GetAllocatedBytesForCurrentThread() - bytes} bytes allocated");
        foreach (var group in new[] { "front", "back" })
            CheckVisibility(repeatedChoice + "wait 1\nspr showD a\nspr hideD " + group, false);
        var beforeMove = "at 0.1 s a showD b1\nspr hideD back\nat 0.2 spr move a@f2 0";
        CheckVisibility(beforeMove + "\nwait 1", true);
        CheckVisibility("choice:\n  - \"A\":\n    " + beforeMove.Replace("\n", "\n    ") +
            "\n  - \"B\":\n    s a showD f2\nend choice\nwait 1", true);
        var nestedRows = CompilerService.Split(pair +
            "s a showD b1\nat 0.02 delay 0.02 spr move a@f2 0\nat 0.045 spr hideD back\nwait 1\na(pos=b3): \"After\"", "normal");
        Test.Require(ScriptPreprocessorCore.Process(nestedRows, g.Capabilities, g.Catalog, g.Resolver, 60)
            .ExpandedLines.Contains("spr show a b3"), "two layers take four frames at 60 fps");
        var delayedOrder = Compile(pair + "s a showD b1\nat 0.3 spr move a@f2 0\nat 0.6 spr hideD front\nwait 1\na(pos=b3): \"After\"" );
        Test.Require(delayedOrder.ExpandedLines.Any(x => x.Contains("spr show a b3") || x.Contains("spr showD a b3")), "delayed move precedes delayed hide");
        foreach (var slide in new[] { "al", "ar" })
            CheckVisibility($"s a showD b1\nspr move a@f2 0\nspr {slide} a\nspr hideD back", false);
        foreach (var other in new[] { "spr move a@b2 0", "wait 1" })
            CheckVisibility("s a showD b1\nchoice:\n  - \"A\":\n    spr move a@f2 0\n  - \"B\":\n    " + other + "\nend choice\nspr hideD front", false);
        Test.Require(Compile(pair + "spr move front@b1 0").ExpandedLines.Contains("spr move front b1 0"), "legacy group speed");
        Test.Require(Compile("load spr front hero\nload end\nspr move front@b1 0").ExpandedLines.Contains("spr move front@b1 0"), "literal grouped name");
        CheckVisibility("s a showD f2\ns b slot f2", true);
        CheckVisibility("s b showD b1\ns a showD f2\ns b hideD\ns b slot f2", true);
        CheckVisibility("s a showD f2\ns a hideD\ns b showD f2\ns a showD", true);
        CheckVisibility("s a showD f2\ns a hideD\ns a showD 0\ns b showD f2", true);
        CheckVisibility("s a showD f2\ns a hideD\ns a showD\ns b slot f2\ns b ar", false);
        CheckVisibility("s a showD f2\ns b slot f2\ns b showD", false);
        CheckVisibility("s a showD f2\ns b slot f2\ns b showD b1", true);
        CheckVisibility("s a showD f2\ns a hideD\ns a showD\ns b showD f2", false);
        CheckVisibility("s a showD b1\nspr hideD all\ns a ar\nspr hideD back", false);
        CheckVisibility("s a showD b1\ns a hideD\nspr autolayout on\ns a showD\ns b showD b1", true);
        CheckVisibility("s a showD b1\ns a hideD\ns autolayout on\ns autolayout off\ns a showD\ns b showD b1", false);
        CheckVisibility("choice:\n  - \"A\":\n    s a slot f2\n  - \"B\":\n    s a slot b1\nend choice\ns a showD\ns b showD f2", false);
        CheckVisibility("s a showD b1\ns a hideD\nquestion \"Q\":\n  [1] \"one\":\n    s a slot f2\n  [2] \"two\":\n    wait 1\nend question\ns a showD\ns b showD b1", false);

        // Option 2: moving away from a bound source slot releases slot ownership without evicting the moved character.
        CheckVisibility("s a show f3\ns b show f3", false);
        CheckVisibility("s a show f3\ns a move f5 25\ns b ar f3", true);
        CheckVisibility("s a show f3\ns a move f5 25\ns b ar f3\ns hideD back", true);
        CheckVisibility("s a show f3\ns a move f5 25\ns b ar f3\ns hideD front", false);
        CheckVisibility("s a show b2\ns a move f3 25\ns b ar b2", true);
        CheckVisibility("s a show b2\ns a move f3 25\ns b ar b2\ns hideD front", true);
        CheckVisibility("s a show b2\ns a move f3 25\ns b ar b2\ns hideD back", false);
        CheckVisibility("s a show f3\ns a move f5 25\ns a move f3 25\ns b ar f3", false);
        CheckVisibility("s a show f3\ns a movexy 0 2 0.6s\ns b ar f3", true);
        CheckVisibility("s a show f3\ns a movexy 0 3 0s\ns a x 0\ns b ar f3", true);
        CheckVisibility("s a show f3\ns a movexy 0 3 0s\ns a movex 0 1s\ns b ar f3", true);
        CheckVisibility("s a show f3\ns a movexy 0 3 0s\ns a pos 0\ns b ar f3", false);
        CheckVisibility("s a show f3\ns a movexy 0 0 0s\ns b ar f3", false);
        CheckVisibility("s a show f3\ns a movex 11.11 25\ns b ar f3", true);
        CheckVisibility("s a show f3\ns a movex 11.11 25\ns a movex 0 25\ns b ar f3", false);
        CheckVisibility("s a show f3\ns a pos f5\ns b ar f3", true);
        CheckVisibility("s a show f3\ns a x 5\ns b ar f3", true);
        CheckVisibility("s a show f3\ns a move b2 25\ns b ar f3", true);
        CheckVisibility("s a show f3\nchoice:\n- \"A\"\n  s a move f5 25\n- \"B\"\n  s a move f4 25\nend choice\ns b ar f3", true);
        CheckVisibility("s a show f3\nchoice:\n- \"A\"\n  s a move f5 25\n- \"B\"\n  wait 1\nend choice\ns b ar f3", false);
        Test.Require(ScenarioAdvanceRules.PortraitOrder(0, 3, new()
            { (0, "b", "emo", 4, false), (1, "a", "move", 4, false), (2, "b", "ar", 4, false) }) == null,
            "same-beat entrance must not jump ahead of prior move vacating that slot");

        Test.Require(ScenarioAdvanceRules.PortraitOrder(0, 3, new()
            { (0, "a", "jump", 1 | 1024, false), (1, "b", "move", 2 | 1024, false),
              (2, "a", "showd", 1 | 1024, false) })?.SequenceEqual(new[] { 2, 1, 0 }) == true,
            "same selector row is not a shared controller");
        Test.Require(ScenarioAdvanceRules.PortraitOrder(0, 3, new()
            { (0, "a", "jump", 1 | 1024, false), (1, "back", "hide", 224 | 1024, true),
              (2, "a", "showd", 1 | 1024, false) }) == null, "moved row still blocks group reordering");

        // AS-P1-01: FalldownLeftKeep / FalldownRightKeep in colon dialogue compile as actions, not expressions.
        var keepActions = Compile("""
            char aris "爱丽丝" "游戏开发部" spr=aris_spr
            aris(FalldownLeftKeep): "左侧倒地保持"
            aris(FalldownRightKeep): "右侧倒地保持"
            """);
        Test.Require(keepActions.ExpandedLines.Any(s => s.Equals("s aris FalldownLeftKeep", StringComparison.OrdinalIgnoreCase)),
            "FalldownLeftKeep must expand to action command: " + string.Join(" | ", keepActions.ExpandedLines));
        Test.Require(keepActions.ExpandedLines.Any(s => s.Equals("s aris FalldownRightKeep", StringComparison.OrdinalIgnoreCase)),
            "FalldownRightKeep must expand to action command: " + string.Join(" | ", keepActions.ExpandedLines));
        Test.Require(!keepActions.ExpandedLines.Any(s => s.Contains("spr state aris Falldown", StringComparison.OrdinalIgnoreCase)),
            "Falldown*Keep must not be misclassified as spr state");

        // AS-P3-01: quoted amb "load" must be rejected inside beat: / delayed commands and never register KnownAmbIds.
        var quotedAmbInBeat = Compile("""
            beat:
              amb "load" rain Rain.ogg
              wait 1
            end beat
            """);
        Test.Require(quotedAmbInBeat.Diagnostics.Count > 0,
            "quoted amb \"load\" inside beat: must emit diagnostic");
        Test.Require(!quotedAmbInBeat.ExpandedLines.Any(s => s.Contains("amb \"load\"")),
            "quoted amb \"load\" inside beat: must not pass through");
        var quotedAmbDelayed = Compile("at 0.5 amb \"load\" rain Rain.ogg");
        Test.Require(quotedAmbDelayed.Diagnostics.Count > 0,
            "delayed quoted amb \"load\" must emit diagnostic");

        var modes = Compile("""
            load se rain SE_Rain_02.wav
            load se mode SE_Rain_02.wav
            load end
            se mode RAIN LOOP
            se play rain
            se rain
            se mode
            se mode loop
            se "mode" once
            se mode "rain" once
            at 1 se mode rain loop
            """);
        Test.Require(modes.ExpandedLines.Where(s => s.StartsWith("se ")).SequenceEqual(new[] {
            "se mode rain loop", "se play rain", "se play rain once", "se play mode once",
            "se play mode loop", "se play mode once", "se mode rain once"
        }) && modes.ExpandedLines.Any(s => s.EndsWith("se mode rain loop") && !s.StartsWith("se ")),
            "SE mode, explicit one-shot shorthand, literal mode asset and delayed preset");

        foreach (var badMode in new[] { "se mode rain", "se mode rain bad", "se mode rain loop extra", "se mode rain \"once\"" })
        {
            var rejectedMode = Compile(badMode);
            Test.Require(rejectedMode.DiagnosticDetails.Any(d => d.Code == "InvalidSeMode") &&
                !rejectedMode.ExpandedLines.Any(s => s.StartsWith("se ")), "Malformed SE mode must not play mode");
        }

        var legacyTweens = Compile("""
            load spr a aris_spr
            load se rain SE_Rain_02.wav
            load end
            s a showD f3
            s a scale 1.5 0
            s a hl 0.41 0.3
            s back hl 1 1.5
            se vol rain 0 2
            st anchor=bottom serial next=now "雨停了。"
            stm serial next=done "早上好。"
            stm instant "next=now"
            """);
        Test.Require(legacyTweens.Diagnostics.Count == 0, string.Join("\n", legacyTweens.Diagnostics));
        var bottom = legacyTweens.ExpandedLines.FindIndex(l => l.Contains("雨停了。"));
        Test.Require(bottom >= 0 && legacyTweens.ScenarioLines[bottom].Owner == ScenarioAdvanceOwner.Immediate &&
            (legacyTweens.ScenarioLines[bottom + 1].Markers & ScenarioLineMarkers.ContinueAfterTyping) != 0 &&
            legacyTweens.ScenarioLines[bottom + 2].Owner == ScenarioAdvanceOwner.Text, "S16 subtitle modes");
        foreach (var line in new[] { "s a scale -1", "spr offset a 2 -1 0", "s a offset 2 0", "bg offset 12 -3 1", "cover offset A 2 0" })
            Test.Require(Compile("load spr a aris_spr\nload end\n" + line).Diagnostics.Count == 0, "S16.22 signed transforms: " + line);
        foreach (var invalid in new[] { "s a scale NaN", "s a offset 1", "s a offset 1 2 -1", "s a offset 0 0 1s", "s a hl 1.2 0", "se vol rain 0 -1" })
            Test.Require(Compile(invalid).Diagnostics.Count > 0, "S16 invalid tween: " + invalid);

        foreach (var line in new[] { "cover offset \"123\" 20 30 0", "bg offset 0 0 -1", "cover offset room 1 2 3 4" })
            Test.Require(Compile(line).DiagnosticDetails.Any(d => d.Code == "InvalidImageOffset"), "Invalid image offset: " + line);
        foreach (var line in new[] { "bg offset 0.2", "cover offset 0.25" })
            Test.Require(Compile(line).ExpandedLines.Any(s => s.Contains(" set offset ")), "Legacy offset asset: " + line);
        foreach (var delta in new[] { "offset 2 0", "offset 0 1" })
        {
            var displaced = Compile("load spr a aris_spr\nload spr b aris_spr\nload end\ns a showD f3\ns a " + delta +
                "\ns b showD f3\na(pos=b3): \"After\"");
            Test.Require(displaced.ExpandedLines.Any(s => s == "s a pos b3"), "Offset releases a slot: " + delta);
        }
        var pairs = Compile("""
            load end
            st [-1200 , -530] serial next=now "[ruby=あめ]雨[/ruby]#n[wa:100]停了。"
            stm [0,0] size=0 next=done "文字"
            str [1200,0] size=256 instant "[1,2]"
            st "原稿 \"[1,2]\""
            """);
        Test.Require(pairs.Diagnostics.Count == 0, string.Join("\n", pairs.Diagnostics));
        Test.Require(ScriptPreprocessorCore.TrySubtitlePosition(pairs.ExpandedLines.First(l => l.Contains("停了")),
            out var paired, out var px, out var py) && paired && px == -1200 && py == -530, "subtitle unit coordinates");
        foreach (var invalid in new[] { "[1]", "[1,2] x=1", "[1,2] 0", "[1,2] anchor=bottom", "[1,2] [1,2]",
            "instant [1,2]", "[1,2] size=257", "[1,2] size=-1", "[NaN,1]", "[1,\"2\"]", "[1,2] size=2.5", "\"hi\" [1,2]" })
            Test.Require(Compile($"st {invalid} \"text\"").Diagnostics.Count > 0, "invalid position: " + invalid);

        // S02: high-level dialogue/narrator `tc` modifier preserves highlight & modifiers, sets ContinueAfterTyping, clears inside beat:, and round-trips through ASB.
        var tcScript = """
            char aris "爱丽丝" "游戏开发部" spr=aris_spr
            aris(tc): "单行高亮自动继续"
            aris(01, tc): "带表情高亮自动继续"
            _(tc): "旁白自动继续"
            aris(state=tc): "显式表情名tc不自动继续"
            beat:
              aris(tc): "节拍内自动继续失效"
            end beat
            """;
        var tcRes = Compile(tcScript);
        Test.Require(tcRes.Diagnostics.Count == 0, "S02 tc diagnostics: " + string.Join("\n", tcRes.Diagnostics));
        int FindExpanded(string contains) => tcRes.ExpandedLines.FindIndex(l => l.Contains(contains, StringComparison.Ordinal));
        var idxPlain = FindExpanded("单行高亮自动继续");
        var idxExpr = FindExpanded("带表情高亮自动继续");
        var idxNar = FindExpanded("旁白自动继续");
        var idxState = FindExpanded("显式表情名tc不自动继续");
        var idxBeat = FindExpanded("节拍内自动继续失效");
        Test.Require(idxPlain >= 0 && tcRes.ExpandedLines[idxPlain].StartsWith("th aris "), "aris(tc) must keep th highlight");
        Test.Require((tcRes.ScenarioLines[idxPlain].Markers & ScenarioLineMarkers.ContinueAfterTyping) != 0, "aris(tc) must set ContinueAfterTyping");
        Test.Require(idxExpr >= 1 && tcRes.ExpandedLines[idxExpr - 1] == "spr state aris 01" && tcRes.ExpandedLines[idxExpr].StartsWith("th aris "),
            "aris(01, tc) must emit spr state + th");
        Test.Require((tcRes.ScenarioLines[idxExpr].Markers & ScenarioLineMarkers.ContinueAfterTyping) != 0 &&
            tcRes.ScenarioLines[idxExpr].Start == idxExpr - 1 && tcRes.ScenarioLines[idxExpr].End == idxExpr + 1,
            "aris(01, tc) merged ScenarioLineInfo must retain ContinueAfterTyping");
        Test.Require(idxNar >= 0 && tcRes.ExpandedLines[idxNar] == "tc `` `` `旁白自动继续`" &&
            (tcRes.ScenarioLines[idxNar].Markers & ScenarioLineMarkers.ContinueAfterTyping) != 0,
            "_(tc) must emit tc with ContinueAfterTyping");
        Test.Require(idxState >= 1 && tcRes.ExpandedLines[idxState - 1] == "spr state aris tc" &&
            (tcRes.ScenarioLines[idxState].Markers & ScenarioLineMarkers.ContinueAfterTyping) == 0,
            "state=tc must remain expression name without ContinueAfterTyping");
        Test.Require(idxBeat >= 0 && (tcRes.ScenarioLines[idxBeat].Markers & ScenarioLineMarkers.ContinueAfterTyping) == 0,
            "beat: must clear ContinueAfterTyping");
        var asbBytes = AsbBinaryCodec.Write(Encoding.UTF8.GetBytes(tcScript), g.Ids.ProfileId, g.Ids.SnapshotId, tcRes);
        var decoded = AsbBinaryCodec.Read(asbBytes).Script;
        Test.Require((decoded.ScenarioLines[idxExpr].Markers & ScenarioLineMarkers.ContinueAfterTyping) != 0 &&
            (decoded.ScenarioLines[idxState].Markers & ScenarioLineMarkers.ContinueAfterTyping) == 0 &&
            (decoded.ScenarioLines[idxBeat].Markers & ScenarioLineMarkers.ContinueAfterTyping) == 0,
            "ASB round-trip must preserve ContinueAfterTyping marker on high-level tc");

        var tcChorus = Compile("""
            char aris "爱丽丝" "游戏开发部" spr=aris_spr
            char momoi "桃井" "游戏开发部" spr=momoi_spr
            all(tc, name="大家"): "全体齐声自动继续"
            aris+momoi(tc): "双人齐声自动继续"
            """);
        Test.Require(tcChorus.Diagnostics.Count == 0, "S02 chorus tc diagnostics: " + string.Join("\n", tcChorus.Diagnostics));
        var idxAll = tcChorus.ExpandedLines.FindIndex(l => l.Contains("全体齐声自动继续", StringComparison.Ordinal));
        var idxPair = tcChorus.ExpandedLines.FindIndex(l => l.Contains("双人齐声自动继续", StringComparison.Ordinal));
        Test.Require(idxAll >= 0 && tcChorus.ExpandedLines[idxAll].StartsWith("th all ") &&
            (tcChorus.ScenarioLines[idxAll].Markers & ScenarioLineMarkers.ContinueAfterTyping) != 0,
            "all(tc) must keep th all highlight and set ContinueAfterTyping");
        Test.Require(idxPair >= 0 && tcChorus.ExpandedLines[idxPair].StartsWith("th aris+momoi ") &&
            (tcChorus.ScenarioLines[idxPair].Markers & ScenarioLineMarkers.ContinueAfterTyping) != 0,
            "aris+momoi(tc) must keep th highlight and set ContinueAfterTyping");

        var tcDelayed = Compile("""
            char aris "爱丽丝" "游戏开发部" spr=aris_spr
            at 0.5 aris(tc): "延迟对白非法"
            aris: "后续普通对白不得被污染"
            """);
        Test.Require(tcDelayed.Diagnostics.Count > 0, "at 0.5 aris(tc) must emit diagnostic");
        var idxFollow = tcDelayed.ExpandedLines.FindIndex(l => l.Contains("后续普通对白不得被污染", StringComparison.Ordinal));
        Test.Require(idxFollow >= 0 && (tcDelayed.ScenarioLines[idxFollow].Markers & ScenarioLineMarkers.ContinueAfterTyping) == 0,
            "failed delayed tc must not leak ContinueAfterTyping to following dialogue");

        Console.WriteLine("Touch/question tests passed: finite geometry, arbitration, 2/3/1, Int64, revisit targets, nested branches, CST edits, ASB and translated fields.");
    }
}
