using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using OpenUtau.Core.Ustx;

namespace OpenUtau.Core.Assistant.Tools {
    /// <summary>轨道推子（dB）。Core 里没有现成的命令，这里补一个可撤销的实现。</summary>
    internal sealed class SetTrackVolumeCommand : UCommand {
        readonly UTrack track;
        readonly double newValue;
        readonly double oldValue;

        public SetTrackVolumeCommand(UTrack track, double volume) {
            this.track = track;
            newValue = volume;
            oldValue = track.Volume;
        }

        public override ValidateOptions ValidateOptions => new ValidateOptions { SkipTiming = true };
        public override void Execute() => track.Volume = newValue;
        public override void Unexecute() => track.Volume = oldValue;
        public override string ToString() => "Change track volume";
    }

    /// <summary>轨道声像（-1 左 .. +1 右）。</summary>
    internal sealed class SetTrackPanCommand : UCommand {
        readonly UTrack track;
        readonly double newValue;
        readonly double oldValue;

        public SetTrackPanCommand(UTrack track, double pan) {
            this.track = track;
            newValue = pan;
            oldValue = track.Pan;
        }

        public override ValidateOptions ValidateOptions => new ValidateOptions { SkipTiming = true };
        public override void Execute() => track.Pan = newValue;
        public override void Unexecute() => track.Pan = oldValue;
        public override string ToString() => "Change track pan";
    }

    /// <summary>轨道静音。改完会重算全部轨道的有效静音状态（独奏优先）。</summary>
    internal sealed class SetTrackMuteCommand : UCommand {
        readonly UProject project;
        readonly UTrack track;
        readonly bool newValue;
        readonly bool oldValue;
        readonly bool[] oldMuted;

        public SetTrackMuteCommand(UProject project, UTrack track, bool mute) {
            this.project = project;
            this.track = track;
            newValue = mute;
            oldValue = track.Mute;
            oldMuted = project.tracks.Select(item => item.Muted).ToArray();
        }

        public override ValidateOptions ValidateOptions => new ValidateOptions { SkipTiming = true };

        public override void Execute() {
            track.Mute = newValue;
            ToolContext.RefreshMuted(project);
        }

        public override void Unexecute() {
            track.Mute = oldValue;
            for (int i = 0; i < project.tracks.Count && i < oldMuted.Length; i++) {
                project.tracks[i].Muted = oldMuted[i];
            }
        }

        public override string ToString() => "Change track mute";
    }

    /// <summary>轨道独奏。改完会重算全部轨道的有效静音状态。</summary>
    internal sealed class SetTrackSoloCommand : UCommand {
        readonly UProject project;
        readonly UTrack track;
        readonly bool newValue;
        readonly bool oldValue;
        readonly bool[] oldMuted;

        public SetTrackSoloCommand(UProject project, UTrack track, bool solo) {
            this.project = project;
            this.track = track;
            newValue = solo;
            oldValue = track.Solo;
            oldMuted = project.tracks.Select(item => item.Muted).ToArray();
        }

        public override ValidateOptions ValidateOptions => new ValidateOptions { SkipTiming = true };

        public override void Execute() {
            track.Solo = newValue;
            ToolContext.RefreshMuted(project);
        }

        public override void Unexecute() {
            track.Solo = oldValue;
            for (int i = 0; i < project.tracks.Count && i < oldMuted.Length; i++) {
                project.tracks[i].Muted = oldMuted[i];
            }
        }

        public override string ToString() => "Change track solo";
    }

    /// <summary>替换整条轨道的混音 FX 状态（null 表示彻底关闭这条链）。</summary>
    /// <summary>混音类工具的公共部分：目标轨道集合、预设表。</summary>
    internal static class MixToolSupport {
        public const double MinVolumeDb = -24;
        public const double MaxVolumeDb = 24;

        /// <summary>按 all_tracks 决定作用的轨道集合。</summary>
        public static List<UTrack> Tracks(ToolScope scope, JsonElement arguments) {
            if (ToolArgs.GetBool(arguments, "all_tracks", false)) {
                if (scope.Project.tracks.Count == 0) {
                    throw new AssistantToolException("当前工程里没有轨道");
                }
                return scope.Project.tracks.ToList();
            }
            return new List<UTrack> { ToolContext.RequireTrack(scope) };
        }

        public static string Describe(UProject project, IReadOnlyList<UTrack> tracks, string action) {
            if (tracks.Count == 1) {
                int index = project.tracks.IndexOf(tracks[0]);
                return $"{action}（轨道 {index + 1}「{tracks[0].TrackName}」）";
            }
            return $"{action}（共 {tracks.Count} 条轨道）";
        }

        public static string NormalizePresetKey(string name) => name.Trim().ToLowerInvariant();
    }

    /// <summary>轨道音量。</summary>
    internal sealed class SetTrackVolumeTool : AssistantToolBase {
        const string Schema = """
{
  "$schema": "http://json-schema.org/draft-07/schema#",
  "type": "object",
  "properties": {
    "track": { "type": "integer", "minimum": 0, "description": "轨道索引，0 起算" },
    "db": { "type": "number", "minimum": -24, "maximum": 24, "description": "推子音量（dB）" },
    "all_tracks": { "type": "boolean", "description": "true 时作用于所有轨道" }
  },
  "required": ["db"],
  "additionalProperties": false
}
""";

        public override AssistantToolSpec Spec { get; } = new AssistantToolSpec(
            "set_track_volume",
            AssistantToolCategory.Mix,
            "轨道音量",
            "设置轨道推子音量，单位 dB，范围 -24..+24。all_tracks 为 true 时一次设置所有轨道。",
            Schema);

        protected override AssistantToolResult InvokeCore(JsonElement arguments) {
            var scope = ToolContext.Resolve(arguments, requirePart: false);
            double db = ToolArgs.RequireRange(
                ToolArgs.GetRequiredDouble(arguments, "db", "推子音量（dB）"),
                MixToolSupport.MinVolumeDb, MixToolSupport.MaxVolumeDb, "轨道音量 db");
            var tracks = MixToolSupport.Tracks(scope, arguments);
            var project = scope.Project;
            return ToolContext.Run(() => {
                var commands = tracks
                    .Select(track => (UCommand)new SetTrackVolumeCommand(track, db))
                    .ToList();
                return new ToolBuild(
                    MixToolSupport.Describe(project, tracks, $"已把音量设为 {ToolArgs.Format(db)} dB"),
                    commands);
            }, after: () => {
                foreach (var track in tracks) {
                    int index = project.tracks.IndexOf(track);
                    if (index >= 0) {
                        DocManager.Inst.ExecuteCmd(
                            new VolumeChangeNotification(index, track.Muted ? -24 : track.Volume));
                    }
                }
            });
        }
    }

    /// <summary>轨道声像。</summary>
    internal sealed class SetTrackPanTool : AssistantToolBase {
        const string Schema = """
{
  "$schema": "http://json-schema.org/draft-07/schema#",
  "type": "object",
  "properties": {
    "track": { "type": "integer", "minimum": 0, "description": "轨道索引，0 起算" },
    "pan": { "type": "number", "minimum": -1, "maximum": 1, "description": "-1 全左，0 居中，+1 全右" },
    "all_tracks": { "type": "boolean", "description": "true 时作用于所有轨道" }
  },
  "required": ["pan"],
  "additionalProperties": false
}
""";

        public override AssistantToolSpec Spec { get; } = new AssistantToolSpec(
            "set_track_pan",
            AssistantToolCategory.Mix,
            "轨道声像",
            "设置轨道声像，-1 全左、0 居中、+1 全右。all_tracks 为 true 时一次设置所有轨道。",
            Schema);

        protected override AssistantToolResult InvokeCore(JsonElement arguments) {
            var scope = ToolContext.Resolve(arguments, requirePart: false);
            double pan = ToolArgs.RequireRange(
                ToolArgs.GetRequiredDouble(arguments, "pan", "声像，-1..+1"),
                -1, 1, "轨道声像 pan");
            var tracks = MixToolSupport.Tracks(scope, arguments);
            var project = scope.Project;
            return ToolContext.Run(() => {
                var commands = tracks
                    .Select(track => (UCommand)new SetTrackPanCommand(track, pan))
                    .ToList();
                return new ToolBuild(
                    MixToolSupport.Describe(project, tracks, $"已把声像设为 {ToolArgs.Format(pan)}"),
                    commands);
            }, after: () => {
                foreach (var track in tracks) {
                    int index = project.tracks.IndexOf(track);
                    if (index >= 0) {
                        DocManager.Inst.ExecuteCmd(new PanChangeNotification(index, track.Pan));
                    }
                }
            });
        }
    }

    /// <summary>轨道静音。</summary>
    internal sealed class SetTrackMuteTool : AssistantToolBase {
        const string Schema = """
{
  "$schema": "http://json-schema.org/draft-07/schema#",
  "type": "object",
  "properties": {
    "track": { "type": "integer", "minimum": 0, "description": "轨道索引，0 起算" },
    "mute": { "type": "boolean", "description": "true 静音，false 取消静音" },
    "all_tracks": { "type": "boolean", "description": "true 时作用于所有轨道" }
  },
  "required": ["mute"],
  "additionalProperties": false
}
""";

        public override AssistantToolSpec Spec { get; } = new AssistantToolSpec(
            "set_track_mute",
            AssistantToolCategory.Mix,
            "轨道静音",
            "静音或取消静音指定轨道；会自动重算独奏带来的连带静音。all_tracks 为 true 时作用于所有轨道。",
            Schema);

        protected override AssistantToolResult InvokeCore(JsonElement arguments) {
            var scope = ToolContext.Resolve(arguments, requirePart: false);
            bool mute = ToolArgs.GetRequiredBool(arguments, "mute", "是否静音");
            var tracks = MixToolSupport.Tracks(scope, arguments);
            var project = scope.Project;
            return ToolContext.Run(() => {
                var commands = tracks
                    .Select(track => (UCommand)new SetTrackMuteCommand(project, track, mute))
                    .ToList();
                string action = mute ? "已静音" : "已取消静音";
                return new ToolBuild(MixToolSupport.Describe(project, tracks, action), commands);
            });
        }
    }

    /// <summary>轨道独奏。</summary>
    internal sealed class SetTrackSoloTool : AssistantToolBase {
        const string Schema = """
{
  "$schema": "http://json-schema.org/draft-07/schema#",
  "type": "object",
  "properties": {
    "track": { "type": "integer", "minimum": 0, "description": "轨道索引，0 起算" },
    "solo": { "type": "boolean", "description": "true 独奏，false 取消独奏" },
    "all_tracks": { "type": "boolean", "description": "true 时作用于所有轨道（常用来一键取消独奏）" }
  },
  "required": ["solo"],
  "additionalProperties": false
}
""";

        public override AssistantToolSpec Spec { get; } = new AssistantToolSpec(
            "set_track_solo",
            AssistantToolCategory.Mix,
            "轨道独奏",
            "独奏或取消独奏指定轨道；有独奏时其余轨道自动静音。all_tracks 为 true 时作用于所有轨道。",
            Schema);

        protected override AssistantToolResult InvokeCore(JsonElement arguments) {
            var scope = ToolContext.Resolve(arguments, requirePart: false);
            bool solo = ToolArgs.GetRequiredBool(arguments, "solo", "是否独奏");
            var tracks = MixToolSupport.Tracks(scope, arguments);
            var project = scope.Project;
            return ToolContext.Run(() => {
                var commands = tracks
                    .Select(track => (UCommand)new SetTrackSoloCommand(project, track, solo))
                    .ToList();
                string action = solo ? "已独奏" : "已取消独奏";
                return new ToolBuild(MixToolSupport.Describe(project, tracks, action), commands);
            });
        }
    }

    /// <summary>逐项设置混音 FX：EQ / 压缩 / 混响。</summary>
}
