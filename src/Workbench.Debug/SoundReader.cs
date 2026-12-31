using static Workbench.Debug.WinMugenLayout;

namespace Workbench.Debug;

/// <summary>あるフレームで鳴っている音1つ。</summary>
/// <param name="Id">鳴らし始めるたびに変わる。同じ間は、同じ音が続いている。</param>
/// <param name="Samples">左右がある時は、交互に並ぶ。</param>
/// <param name="Rate">1秒に進む数。高さを変えて鳴らすと、元の音と違う。</param>
/// <param name="Left">左の大きさ (0〜1)。</param>
public sealed record HeardSound((int Channel, uint Sample, int Started) Id, short[] Samples, int Channels, bool IsLoop, int Rate, double Left, double Right)
{
    public double Seconds => (double)Samples.Length / Channels / Rate;
}

/// <summary>
/// 鳴っている音を、MUGENの音のチャンネルと、音を鳴らす部品 (ALLEG40.DLL) の表から読む。場所は、命令を読んで実測で確かめた (m0/tools/survey_sound.py)。
/// 記録する時は、読んだ場所を残すためだけに使う。
/// </summary>
internal sealed class SoundReader(MemoryView memory, SceneFiles? files = null)
{
    public List<HeardSound> Read()
    {
        List<HeardSound> heard = [];
        if (memory.Read(Audio.On, Audio.HeadSize) is not { } head || head.I32(0) == 0) return heard;
        var (count, table) = (head.I32(Audio.Count - (int)Audio.On), head.U32(Audio.Channels - (int)Audio.On));
        var library = memory.Pointer(Audio.Import) - Audio.ImportOffset;
        if (count is <= 0 or > 256 || (library & 0xFFFF) != 0 || memory.Read(table, count * Audio.ChannelSize) is not { } channels) return heard;
        if (memory.Read(library + Audio.Voices, 256 * Audio.VoiceSize) is not { } voices || memory.Read(library + Audio.Sounding, 64 * Audio.SoundingSize) is not { } sounding) return heard;
        var sources = Sources();
        for (var i = 0; files is not null && i < count; i++)
        {
            var (owner, voice) = (channels.I32(i * Audio.ChannelSize), channels.I32(i * Audio.ChannelSize + 4));
            if (owner == 0 || voice is < 0 or >= 256) continue;
            var (sample, at, started) = (voices.U32(voice * Audio.VoiceSize), voices.I32(voice * Audio.VoiceSize + 4), voices.I32(voice * Audio.VoiceSize + 12));
            if (sample == 0 || at is < 0 or >= 64 || !sources.TryGetValue(sample, out var from) || files.Sound(from.Source, from.Group, from.Number) is not { } sound) continue;
            int Now(int offset) => sounding.I32(at * Audio.SoundingSize + offset);
            var (volume, pan, rate) = (Math.Clamp(Now(Audio.Volume) >> 12, 0, 255) / 255.0, Math.Clamp(Now(Audio.Pan) >> 12, 0, 255) / 255.0, Now(Audio.Frequency) >> 12);
            if (rate is < 100 or > 400_000) continue;
            heard.Add(new((i, sample, started), sound.Samples, sound.Channels, (Now(Audio.Mode) & 1) != 0, rate, volume * (1 - pan), volume * pan));
        }
        return heard;
    }

    /// <summary>読み込まれている音の場所ごとに、どのファイルの何番か。</summary>
    private Dictionary<uint, (SceneSource Source, int Group, int Number)> Sources()
    {
        Dictionary<uint, (SceneSource, int, int)> found = [];
        var game = memory.Pointer(GamePointer);
        foreach (var (data, def) in new CharacterList(memory).Defs()) Add(data + Audio.CharacterSounds, new(SceneKind.Character, def));
        var motif = memory.Read(game + Scene.MotifDef, 260) is { } name ? EngineText.Ansi.GetString(name.Data).Split('\0')[0] : "";
        Add(game + Audio.FightSounds, new(SceneKind.Fight, motif));
        Add(game + Audio.CommonSounds, new(SceneKind.Effects, motif));
        return found;

        void Add(uint at, SceneSource source)
        {
            if (memory.Read(memory.Pointer(memory.Pointer(at)), Pool.Size) is not { } pool) return;
            var (stride, capacity) = (pool.I32(Pool.Stride), pool.I32(Pool.Capacity));
            if (stride is < 4 or > 64 || capacity is <= 0 or > 100_000 || memory.Read(pool.U32(Pool.Items), capacity * stride) is not { } items || memory.Read(pool.U32(Pool.Index), capacity * Pool.EntrySize) is not { } index) return;
            for (var i = 0; files is not null && i < capacity; i++)
                if (index.I32(i * Pool.EntrySize + Pool.EntryUsed) != 0) found.TryAdd(items.U32(i * stride), (source, index.I32(i * Pool.EntrySize + 8), index.I32(i * Pool.EntrySize + Pool.EntryKey)));
        }
    }
}
