using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace MMH
{
    /// <summary>
    /// The monitor layout (position and rotation of each monitor) saved for each profile,
    /// in layouts.json next to the exe. Monitors are identified by their device id
    /// (MonitorInfo.Key), the same key the orientation store uses.
    /// </summary>
    public class LayoutStore
    {
        public class Entry
        {
            public string Key { get; set; } = "";
            public int X { get; set; }
            public int Y { get; set; }
            public int Orientation { get; set; }
            public int Width { get; set; }
            public int Height { get; set; }
            public bool IsPrimary { get; set; }

            /// <summary>Monitor number when it was saved (as Identify Monitors shows it), for labels only.</summary>
            public int Number { get; set; }
        }

        private readonly string _path;
        private Dictionary<string, List<Entry>> _data = new();

        public LayoutStore(string path)
        {
            _path = path;
            try
            {
                if (File.Exists(_path))
                    _data = JsonSerializer.Deserialize<Dictionary<string, List<Entry>>>(File.ReadAllText(_path)) ?? new();
            }
            catch
            {
                _data = new();
            }
        }

        private static string Key(int profile) => $"Profile{profile}";

        public List<Entry>? Get(int profile) =>
            _data.TryGetValue(Key(profile), out var list) && list.Count > 0 ? list : null;

        public void Save(int profile, IEnumerable<Entry> entries)
        {
            _data[Key(profile)] = entries.ToList();
            Write();
        }

        public static Entry FromMonitor(MonitorHelper.MonitorInfo m) => new()
        {
            Key = m.Key,
            X = m.PositionX,
            Y = m.PositionY,
            Orientation = m.Orientation,
            Width = m.Width,
            Height = m.Height,
            IsPrimary = m.IsPrimary,
            Number = m.Index,
        };

        /// <summary>
        /// Fixes saved entries filed under the wrong monitor id. Builds before #23 could save a monitor under
        /// the id of another monitor that had once been attached to the same output, so the entry matched no
        /// connected monitor ("not connected") or duplicated another entry's id.
        /// An entry is re-pointed only when exactly one connected monitor fits: not already used by that
        /// layout, and the same resolution (either way round). Returns a description of each change; saves if any.
        /// </summary>
        public List<string> RepairKeys(List<MonitorHelper.MonitorInfo> live)
        {
            var changes = new List<string>();
            var liveByKey = live.Where(m => !string.IsNullOrEmpty(m.Key))
                .GroupBy(m => m.Key).ToDictionary(g => g.Key, g => g.First());

            foreach (var (name, entries) in _data)
            {
                // Entries that really are a connected monitor: one per monitor, and its size must match.
                var claimed = new HashSet<string>();
                var suspect = new List<Entry>();
                foreach (var group in entries.GroupBy(e => e.Key))
                {
                    if (!liveByKey.TryGetValue(group.Key, out var m))
                    {
                        suspect.AddRange(group);
                        continue;
                    }
                    var keep = group.Where(e => SameSize(e, m))
                        .OrderByDescending(e => e.Number == m.Index).FirstOrDefault();
                    if (keep != null) claimed.Add(group.Key);
                    suspect.AddRange(group.Where(e => e != keep));
                }

                foreach (var e in suspect)
                {
                    var fits = liveByKey.Values.Where(m => !claimed.Contains(m.Key) && SameSize(e, m)).ToList();
                    if (fits.Count > 1) fits = fits.Where(m => m.Index == e.Number).ToList();
                    if (fits.Count != 1) continue;

                    var m = fits[0];
                    changes.Add($"{name}: {e.Width}x{e.Height} entry moved from {e.Key} to {m.Key} (monitor {m.Index})");
                    e.Key = m.Key;
                    claimed.Add(m.Key);
                }
            }

            if (changes.Count > 0) Write();
            return changes;
        }

        private static bool SameSize(Entry e, MonitorHelper.MonitorInfo m) =>
            (e.Width == m.Width && e.Height == m.Height) || (e.Width == m.Height && e.Height == m.Width);

        public void Clear(int profile)
        {
            if (_data.Remove(Key(profile))) Write();
        }

        private void Write()
        {
            try
            {
                File.WriteAllText(_path,
                    JsonSerializer.Serialize(_data, new JsonSerializerOptions { WriteIndented = true }),
                    Encoding.UTF8);
            }
            catch
            {
                // Not fatal: the layout just isn't remembered.
            }
        }

        /// <summary>
        /// Works out where the monitors that are on now should go for a saved layout.
        /// Positions are shifted so the current primary stays at 0,0. Returns null (with a reason)
        /// when the layout can't be used, e.g. the current primary isn't part of it.
        /// </summary>
        public static List<MonitorHelper.LayoutTarget>? Plan(List<Entry> layout, List<MonitorHelper.MonitorInfo> live, out string reason)
        {
            var byKey = layout.GroupBy(e => e.Key).ToDictionary(g => g.Key, g => g.First()); // tolerate duplicate ids
            var primary = live.FirstOrDefault(m => m.IsPrimary);
            if (primary == null || !byKey.TryGetValue(primary.Key, out var p))
            {
                reason = "the current primary monitor isn't in the saved layout";
                return null;
            }

            var targets = live.Where(m => byKey.ContainsKey(m.Key))
                .Select(m =>
                {
                    var e = byKey[m.Key];
                    return new MonitorHelper.LayoutTarget(m.DeviceName, e.X - p.X, e.Y - p.Y, e.Orientation);
                })
                .ToList();

            bool alreadyThere = targets.All(t =>
            {
                var m = live.First(x => x.DeviceName == t.DeviceName);
                return m.PositionX == t.X && m.PositionY == t.Y && m.Orientation == t.Orientation;
            });
            reason = alreadyThere ? "already matches" : "";
            return targets;
        }
    }
}
