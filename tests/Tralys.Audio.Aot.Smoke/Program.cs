using Tralys.Audio;

var failures = new List<string>();

void Check(bool condition, string what)
{
    if (!condition)
        failures.Add(what);
}

var mp3 = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "stereo-44100-id3.mp3"));
var clip = AudioClip.Decode(mp3);
Check(clip.Channels == 2 && clip.SampleRate == 44100, "the vector decodes as 44.1 kHz stereo");
Check(clip.FrameCount > 0, "the vector decodes to samples");

var mixer = new Mixer(48000, 4, 4, 1);
var voice = mixer.Play(new AudioTrack(mp3));
var block = new float[12000 * 2];
mixer.Mix(block);
Check(mixer.IsAlive(voice), "a streamed track plays past its first quarter second");
Check(block.Any(sample => sample != 0f), "a streamed track's first quarter second carries sound");

if (failures.Count == 0)
{
    Console.WriteLine("Tralys.Audio AOT smoke passed.");
    return 0;
}

foreach (var failure in failures)
    Console.Error.WriteLine($"FAILED: {failure}");
return 1;
