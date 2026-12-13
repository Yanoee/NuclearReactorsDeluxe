using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Sounds;
using Microsoft.Xna.Framework;

namespace NuclearReactorsDeluxe;

// How sound gets round the boat (design/33). Every room people use has a 1MC speaker in its ceiling, placed by the plugin
// so it works on any sub: not in ballast tanks, bilges, ducts or crawlspaces (see Place). A call plays
// from the nearest one by the way sound travels (one only: several copies a few ms apart sound metallic). Every shut door in the way muffles and turns it down, and so does water. Positional sounds (the plant,
// the chime, the siren) follow the same rule while they play: behind a shut door the reactor is a faint rumble.
static class ShipSpeakers
{
    public sealed record Speaker(Hull? Hull, Vector2 Offset)
    {
        public Vector2 WorldPosition => Hull != null ? new Vector2(Hull.WorldRect.X + Offset.X, Hull.WorldRect.Y + Offset.Y) : Offset;
    }

    public sealed class Part(Speaker speaker, double startAt, float weight)
    {
        public readonly Speaker Speaker = speaker;
        public readonly double StartAt = startAt;
        public readonly float Weight = weight;
        public SoundChannel? Channel;
        public bool Started;
    }

    public sealed class Announcement(Sound sound, float gain, bool looping)
    {
        public readonly Sound Sound = sound;
        public readonly float Gain = gain;
        public readonly bool Looping = looping;
        public readonly List<Part> Parts = [];
        public float Volume = 1f;
        public bool Stopped;

        public bool IsPlaying => !Stopped && Parts.Any(p => !p.Started || p.Channel is { IsPlaying: true });

        public void Stop()
        {
            Stopped = true;
            foreach (Part p in Parts) { p.Channel?.FadeOutAndDispose(); }
        }
    }

    static readonly float[] Weights = [1f];
    const float Range = 3000f;  // full volume out to 40 % of this: a speaker fills its own room
    static readonly List<Announcement> playing = [];
    static readonly List<(SoundChannel Channel, Hull? Hull, Vector2 Offset, float Gain, float Range)> tracked = [];
    static List<Speaker> speakers = [];
    static Submarine? placedIn;
    static float refresh;

    // The reactor room gets one over the reactor and the command room one over the helm, before anything else. Then every
    // room people use gets one, one more per 6 m of a long room; speakers only keep apart inside the same room. Big boats
    // get a few extra in their largest rooms, picked the same way every time for the same boat.
    static List<Speaker> Place(Submarine sub)
    {
        var list = new List<Speaker>();
        void Add(Hull hull, float x)
        {
            var offset = new Vector2(x - hull.WorldRect.X, -28f);
            if (!list.Any(s => s.Hull == hull && Math.Abs(s.Offset.X - offset.X) < 350f)) { list.Add(new Speaker(hull, offset)); }
        }
        foreach (Item item in Item.ItemList.Where(i => i.Submarine == sub && i.CurrentHull != null))
        {
            if (item.GetComponent<Reactor>() != null || item.GetComponent<Steering>() != null) { Add(item.CurrentHull, item.WorldPosition.X); }
        }
        var rooms = Hull.HullList.Where(h => h.Submarine == sub).OrderBy(h => h.ID).Where(hull =>
        {
            string room = hull.RoomName.ToLowerInvariant();
            return !room.Contains("ballast") && !room.Contains("bilge") && (!hull.IsWetRoom || room.Contains("airlock")) &&
                hull.WorldRect.Height >= 120 && hull.WorldRect.Width >= 120;
        }).ToList();
        foreach (Hull hull in rooms)
        {
            Rectangle r = hull.WorldRect;
            int count = Math.Max(1, r.Width / 600);
            for (int i = 0; i < count; i++) { Add(hull, r.X + r.Width * (i + 0.5f) / count); }
        }
        var random = new Random(sub.Info.Name.Aggregate(17, (h, c) => h * 31 + c));  // string hashes change every run
        int extra = sub.Borders.Width / 1500;
        foreach (Hull hull in rooms.Where(h => h.WorldRect.Width > 400).OrderBy(_ => random.Next()).Take(extra))
        {
            Add(hull, hull.WorldRect.X + hull.WorldRect.Width * (0.2f + 0.6f * (float)random.NextDouble()));
        }
        return list;
    }

    static Vector2 Ear => Character.Controlled?.WorldPosition ?? GameMain.GameScreen.Cam.WorldViewCenter;

    // How a sound at a place reaches you: the share of its volume that gets here, and whether it's muffled.
    public static (float Gain, bool Muffled) Hearing(Vector2 at, float range)
    {
        Vector2 ear = Ear;
        Hull? mine = Character.Controlled?.CurrentHull ?? Hull.FindHull(ear, null, true);
        Hull? there = Hull.FindHull(at, null, true);
        bool underwater = Character.Controlled?.AnimController.HeadInWater == true;
        if (mine == null || there == null) { return (mine == there ? 1f : 0.4f, mine != there || underwater); }
        float water = (1f - 0.5f * Math.Max(mine.WaterPercentage, there.WaterPercentage) / 100f) * (underwater ? 0.6f : 1f);
        if (mine == there || mine.GetApproximateDistance(ear, at, there, range * 2f) < float.MaxValue) { return (water, underwater); }
        float through = mine.GetApproximateDistance(ear, at, there, range * 3f, 3f);
        return ((through < range ? 0.3f : 0.12f) * water, true);
    }

    // A positional sound that keeps following the rule while it plays.
    public static void Track(SoundChannel channel, Vector2 at, float gain, float range)
    {
        var (g, muffled) = Hearing(at, range);
        channel.Gain = gain * g;
        channel.Muffled = muffled;
        Hull? hull = Hull.FindHull(at, null, true);
        Vector2 offset = hull != null ? new Vector2(at.X - hull.WorldRect.X, at.Y - hull.WorldRect.Y) : at;
        tracked.Add((channel, hull, offset, gain, range));
    }

    public static Announcement? Announce(Sound? sound, float gain, bool looping = false)
    {
        if (sound == null) { return null; }
        Submarine? sub = Character.Controlled?.Submarine ?? Submarine.MainSub;
        if (sub != placedIn)
        {
            placedIn = sub;
            speakers = sub == null ? [] : Place(sub);
        }
        var a = new Announcement(sound, gain, looping);
        Vector2 ear = Ear;
        Hull? mine = Character.Controlled?.CurrentHull ?? Hull.FindHull(ear, null, true);
        var nearest = speakers
            .Where(s => s.Hull is not { Removed: true })
            .Select(s => (s, d: mine == null ? Vector2.Distance(ear, s.WorldPosition) : mine.GetApproximateDistance(ear, s.WorldPosition, s.Hull!, 5000f, 3f)))
            .Where(x => x.d < float.MaxValue).OrderBy(x => x.d).Take(Weights.Length).ToList();
        for (int i = 0; i < nearest.Count; i++)
        {
            a.Parts.Add(new Part(nearest[i].s, Timing.TotalTime + nearest[i].d / 34300f, Weights[i]));  // a metre in 3 ms
        }
        if (a.Parts.Count == 0)
        {
            var channel = sound.Play(gain, SoundManager.SoundCategoryDefault);
            if (channel != null) { channel.Looping = looping; }
            a.Parts.Add(new Part(new Speaker(null!, ear), 0, 1f) { Started = true, Channel = channel });
        }
        playing.Add(a);
        Update(0f);
        return a;
    }

    public static void Update(float deltaTime)
    {
        bool check = (refresh -= deltaTime) <= 0f;
        if (check) { refresh = 0.25f; }
        foreach (Announcement a in playing.ToList())
        {
            if (!a.IsPlaying)
            {
                playing.Remove(a);
                continue;
            }
            foreach (Part p in a.Parts)
            {
                if (p.Speaker.Hull is { Removed: true }) { p.Channel?.FadeOutAndDispose(); continue; }
                Vector2 at = p.Speaker.WorldPosition;
                if (!p.Started && Timing.TotalTime >= p.StartAt)
                {
                    p.Started = true;
                    var (g, muffled) = Hearing(at, Range);
                    p.Channel = a.Sound.Play(a.Gain * a.Volume * p.Weight * g, Range, 1f, at, muffle: muffled);
                    if (p.Channel != null) { p.Channel.Looping = a.Looping; }
                }
                else if (p.Channel is { IsPlaying: true } c && p.Speaker.Hull != null)
                {
                    c.Position = new Vector3(at, 0f);
                    if (check || deltaTime == 0f)
                    {
                        var (g, muffled) = Hearing(at, Range);
                        c.Gain = a.Gain * a.Volume * p.Weight * g;
                        c.Muffled = muffled;
                    }
                }
                else if (p.Channel is { IsPlaying: true } solo && p.Speaker.Hull == null) { solo.Gain = a.Gain * a.Volume; }
            }
        }
        tracked.RemoveAll(t => !t.Channel.IsPlaying || t.Hull is { Removed: true });
        foreach (var (channel, hull, offset, gain, range) in tracked)
        {
            Vector2 at = hull != null ? new Vector2(hull.WorldRect.X + offset.X, hull.WorldRect.Y + offset.Y) : offset;
            channel.Position = new Vector3(at, 0f);
            if (!check) { continue; }
            var (g, muffled) = Hearing(at, range);
            channel.Gain = gain * g;
            channel.Muffled = muffled;
        }
    }

    public static void Clear()
    {
        foreach (Announcement a in playing) { a.Stop(); }
        playing.Clear();
        foreach (var t in tracked) { t.Channel.FadeOutAndDispose(); }
        tracked.Clear();
        placedIn = null;
    }
}
