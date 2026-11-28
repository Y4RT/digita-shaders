using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace GTShaderMod
{
    // Menu sounds. Everything is synthesized in code at startup - no audio files needed.
    public partial class Plugin
    {
        internal ConfigEntry<bool> soundsEnabled;
        internal ConfigEntry<float> soundVolume;

        enum Sfx { Open, Close, Click, On, Off, Tab, Preset, Tick, IntroStart, IntroDone }

        AudioSource sfxSource;
        readonly Dictionary<Sfx, AudioClip> sfxClips = new Dictionary<Sfx, AudioClip>();
        bool sfxBuilt;
        float nextTick;
        const int SR = 44100;

        void BindSoundConfig()
        {
            soundsEnabled = B("UI", "Sounds", true, "Menu open/close/click sounds");
            soundVolume   = B("UI", "Sound Volume", 0.5f, "0 - 1");
        }

        void BuildSfx()
        {
            sfxBuilt = true;
            Crumb("sounds: building");
            try
            {
                Crumb("sounds: audio source");
                sfxSource = gameObject.AddComponent<AudioSource>();
                sfxSource.playOnAwake = false;
                sfxSource.spatialBlend = 0f;          // plain 2D UI sound
                sfxSource.ignoreListenerPause = true;

                // (start Hz, end Hz, seconds, volume) notes played one after another
                Add(Sfx.Open,  N(300, 640, 0.07f, 0.9f), N(640, 960, 0.11f, 0.8f));
                Add(Sfx.Close, N(900, 620, 0.06f, 0.8f), N(620, 280, 0.10f, 0.8f));
                Add(Sfx.Click, N(1900, 1300, 0.035f, 0.8f));
                Add(Sfx.On,    N(660, 660, 0.04f, 0.8f), N(990, 990, 0.07f, 0.8f));
                Add(Sfx.Off,   N(660, 660, 0.04f, 0.8f), N(440, 440, 0.07f, 0.8f));
                Add(Sfx.Tab,   N(1000, 1150, 0.045f, 0.6f));
                Add(Sfx.Preset, N(523, 523, 0.06f, 0.8f), N(659, 659, 0.06f, 0.8f), N(784, 784, 0.06f, 0.8f), N(1047, 1047, 0.14f, 0.8f));
                Add(Sfx.Tick,  N(1500, 1500, 0.018f, 0.45f));
                Add(Sfx.IntroStart, N(140, 560, 0.35f, 0.7f));
                Add(Sfx.IntroDone,  N(880, 880, 0.08f, 0.8f), N(1320, 1320, 0.22f, 0.8f));
                Crumb("sounds: built");
            }
            catch (System.Exception e)
            {
                Logger.LogWarning("Sounds unavailable: " + e.Message);
                sfxSource = null;
            }
        }

        static float[] N(float f0, float f1, float dur, float vol) => new[] { f0, f1, dur, vol };

        void Add(Sfx id, params float[][] notes)
        {
            var data = new List<float>();
            foreach (var n in notes)
            {
                int len = Mathf.Max(8, (int)(n[2] * SR));
                double phase = 0;
                for (int i = 0; i < len; i++)
                {
                    float t = i / (float)len;
                    float f = Mathf.Lerp(n[0], n[1], t);
                    phase += 2.0 * Mathf.PI * f / SR;
                    float s = Mathf.Sin((float)phase) * 0.8f + Mathf.Sin((float)phase * 2f) * 0.15f;   // soft, slightly bell-like
                    float attack = Mathf.Clamp01(i / (SR * 0.004f));                                   // no clicks at the start
                    float decay = Mathf.Pow(1f - t, 1.6f);
                    data.Add(s * attack * decay * n[3]);
                }
            }
            CrumbOnce("sounds: creating clip " + id);
            var clip = AudioClip.Create("dg_" + id, data.Count, 1, SR, false);
            clip.SetData(data.ToArray(), 0);
            sfxClips[id] = clip;
        }

        void PlaySfx(Sfx id, float pitch = 1f)
        {
            if (!soundsEnabled.Value || soundVolume.Value < 0.01f) return;
            if (!sfxBuilt) BuildSfx();
            if (sfxSource == null || !sfxClips.TryGetValue(id, out var clip)) return;
            sfxSource.pitch = pitch;
            sfxSource.PlayOneShot(clip, Mathf.Clamp01(soundVolume.Value));
        }

        // Called while a slider is being dragged: a quiet tick whose pitch follows the value
        void SliderTick(float normalized)
        {
            float t = Time.unscaledTime;
            if (t < nextTick) return;
            nextTick = t + 0.045f;
            PlaySfx(Sfx.Tick, Mathf.Lerp(0.8f, 1.4f, Mathf.Clamp01(normalized)));
        }
    }
}
