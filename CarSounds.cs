using System;
using System.Collections.Generic;
using FruktSharedLibrary.Core;
using FruktSharedLibrary.Gameplay;
using FruktSharedLibrary.Interop;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BunchAStuff
{
    /// <summary>
    /// The vehicles' sound: the engine, the tyres on the road, the wind and the squeal of a sliding tyre.
    ///
    /// The engine is recorded loops (Sounds\*.wav, rendered from a physical model of each engine: an inline four
    /// for the car, a cross-plane V8 for the truck) at several speeds, each pulling hard and coasting. Like a
    /// racing game, the two loops either side of the engine speed are crossfaded and pitched to it, and the pulling
    /// and coasting ones are mixed by the throttle. The engine speed comes from a simulated automatic gearbox: the
    /// road speed through the gear and final drive, a torque converter that lets it rev up from a standstill, and
    /// shifts that cut the power for a moment.
    /// </summary>
    internal static class CarSounds
    {
        private sealed class Engine
        {
            internal string Name;
            internal int[] Rpms;
            internal float Idle, Redline, Stall, ShiftTime, Volume;
            internal float[] Gears;
            internal float Final, Reverse;
            internal AudioClip[] On, Off;
            internal AudioClip Start;
        }

        private static readonly Dictionary<string, Engine> Engines = new()
        {
            ["car"] = new Engine
            {
                Name = "car", Rpms = new[] { 850, 1400, 2100, 2900, 3800, 4800, 5900 },
                Idle = 850f, Redline = 6300f, Stall = 2300f, ShiftTime = 0.22f, Volume = 0.9f,
                Gears = new[] { 3.5f, 2.05f, 1.38f, 1.03f, 0.82f }, Final = 4.0f, Reverse = 3.3f,
            },
            ["truck"] = new Engine
            {
                Name = "truck", Rpms = new[] { 650, 1100, 1700, 2400, 3200, 4100, 5100 },
                Idle = 650f, Redline = 5500f, Stall = 1900f, ShiftTime = 0.3f, Volume = 1f,
                Gears = new[] { 4.0f, 2.4f, 1.5f, 1.15f, 0.85f, 0.67f }, Final = 3.4f, Reverse = 3.6f,
            },
        };

        private static AudioClip _road, _wind, _squeal;
        private static bool _loaded, _failed;

        private static AudioClip Load(string name)
        {
            using var stream = typeof(CarSounds).Assembly.GetManifestResourceStream("BunchAStuff.Sounds." + name + ".wav")
                               ?? throw new InvalidOperationException($"'{name}.wav' isn't in the mod.");
            using var memory = new System.IO.MemoryStream();
            stream.CopyTo(memory);
            return Sounds.LoadWav(memory.ToArray(), "BunchAStuff " + name);
        }

        private static bool EnsureLoaded()
        {
            if (_loaded || _failed)
                return _loaded;
            try
            {
                foreach (var e in Engines.Values)
                {
                    e.On = new AudioClip[e.Rpms.Length];
                    e.Off = new AudioClip[e.Rpms.Length];
                    for (int i = 0; i < e.Rpms.Length; i++)
                    {
                        e.On[i] = Load($"{e.Name}_{e.Rpms[i]}_on");
                        e.Off[i] = Load($"{e.Name}_{e.Rpms[i]}_off");
                    }
                    e.Start = Load(e.Name + "_start");
                }
                _road = Load("road");
                _wind = Load("wind");
                _squeal = Load("tyre_squeal");
                _loaded = true;
                FruktLog.Debug("Vehicle sounds loaded");
            }
            catch (Exception ex)
            {
                _failed = true;
                FruktLog.Error("Vehicle sounds couldn't be loaded, so vehicles are silent", ex);
            }
            return _loaded;
        }

        /// <summary>One vehicle's sound.</summary>
        internal sealed class Voice
        {
            private readonly Engine _engine;
            private readonly Transform _root;
            private readonly float _wheelRadius;
            private AudioSource[] _on, _off;
            private AudioSource _road, _wind, _squeal, _starter;
            private bool _running;
            private float _rpm, _load, _startEnds, _shiftLeft, _squealLevel, _fade;
            private int _gear;

            internal Voice(string engine, Transform root, float wheelRadius)
            {
                _engine = Engines.TryGetValue(engine, out var e) ? e : Engines["car"];
                _root = root;
                _wheelRadius = wheelRadius;
            }

            private AudioSource Source(AudioClip clip, bool loop, float minDistance)
            {
                var source = Sounds.PlayClip(clip, _root.position, 0f, 1f, loop);
                source.transform.SetParent(_root, true);
                source.minDistance = minDistance;
                source.maxDistance = 120f;
                source.dopplerLevel = 0.3f;
                if (loop)
                    source.time = UnityEngine.Random.Range(0f, clip.length * 0.9f);   // two cars never line up
                return source;
            }

            private void Build()
            {
                var e = _engine;
                _on = new AudioSource[e.Rpms.Length];
                _off = new AudioSource[e.Rpms.Length];
                for (int i = 0; i < e.Rpms.Length; i++)
                {
                    _on[i] = Source(e.On[i], true, 5f);
                    _off[i] = Source(e.Off[i], true, 5f);
                }
                _road = Source(CarSounds._road, true, 4f);
                _wind = Source(CarSounds._wind, true, 4f);
                _squeal = Source(CarSounds._squeal, true, 6f);
            }

            /// <param name="running">Someone (or the Drive button) is driving it: the engine is on.</param>
            /// <param name="speed">Forward speed, m/s (negative backwards).</param>
            /// <param name="throttle">The pedal: 1 full power, -1 brake or reverse.</param>
            /// <param name="slide">How fast the sliding tyres slide, m/s.</param>
            internal void Update(bool running, float speed, float throttle, int grounded, float slide, float dt)
            {
                if (!_root.Exists() || !EnsureLoaded())
                    return;
                if (_on == null)
                    Build();
                var e = _engine;

                // Starting and stopping.
                if (running && !_running)
                {
                    _running = true;
                    _rpm = e.Idle;
                    _gear = 0;
                    _starter = Source(e.Start, false, 5f);
                    _starter.volume = e.Volume;
                    _startEnds = Time.time + e.Start.length - 0.15f;
                }
                else if (!running && _running)
                {
                    _running = false;
                    if (_starter.Exists())
                        Object.Destroy(_starter.gameObject);
                }

                // The gearbox.
                float wheelRpm = Mathf.Abs(speed) / (2f * Mathf.PI * _wheelRadius) * 60f;
                bool reversing = speed < -0.3f || (throttle < 0f && speed < 0.5f);
                float gas = reversing ? Mathf.Max(0f, -throttle) : Mathf.Max(0f, throttle);
                float geared;
                if (reversing)
                    geared = wheelRpm * e.Reverse * e.Final;
                else
                {
                    geared = wheelRpm * e.Gears[_gear] * e.Final;
                    float up = Mathf.Lerp(2200f, e.Redline * 0.93f, gas);
                    float down = Mathf.Lerp(1150f, e.Redline * 0.45f, gas);
                    if (_shiftLeft <= 0f && geared > up && _gear < e.Gears.Length - 1)
                    {
                        _gear++;
                        _shiftLeft = e.ShiftTime;
                    }
                    else if (_shiftLeft <= 0f && geared < down && _gear > 0)
                    {
                        _gear--;
                        _shiftLeft = e.ShiftTime * 0.7f;
                    }
                    geared = wheelRpm * e.Gears[_gear] * e.Final;
                }
                _shiftLeft -= dt;

                float target;
                if (!_running)
                    target = 0f;
                else if (grounded == 0)
                    target = Mathf.Lerp(e.Idle, e.Redline * 0.97f, gas);              // wheels in the air: it revs free
                else
                {
                    // The torque converter: from a standstill the engine runs up to its stall speed before the
                    // gearing takes over.
                    float converter = Mathf.Lerp(e.Idle, e.Stall, gas);
                    target = Mathf.Max(geared * 1.03f, converter, e.Idle);
                }
                target = Mathf.Min(target, e.Redline);
                bool shifting = _shiftLeft > 0f;
                float rate = target > _rpm ? (shifting ? 4f : 9f) : (shifting ? 14f : 5f);
                _rpm = Mathf.Lerp(_rpm, target, 1f - Mathf.Exp(-rate * dt));
                float loadTarget = _running && !shifting ? gas : 0f;
                _load = Mathf.Lerp(_load, loadTarget, 1f - Mathf.Exp(-(loadTarget > _load ? 12f : 7f) * dt));

                // The engine: the two loops either side of its speed, pulling and coasting.
                bool starting = _running && Time.time < _startEnds && gas < 0.05f;
                _fade = Mathf.MoveTowards(_fade, _running && !starting ? 1f : 0f, dt / (_running ? 0.15f : 0.45f));
                int lo = 0;
                while (lo < e.Rpms.Length - 2 && _rpm > e.Rpms[lo + 1])
                    lo++;
                float between = Mathf.Clamp01((_rpm - e.Rpms[lo]) / (e.Rpms[lo + 1] - e.Rpms[lo]));
                float pull = Mathf.Sqrt(_load), coast = Mathf.Sqrt(1f - _load);
                // A stopping engine is still turning for a moment as it dies away.
                float level = e.Volume * _fade * (_running ? 1f : Mathf.Clamp01(_rpm / e.Idle));
                for (int i = 0; i < e.Rpms.Length; i++)
                {
                    float w = i == lo ? Mathf.Cos(between * Mathf.PI / 2f) : i == lo + 1 ? Mathf.Sin(between * Mathf.PI / 2f) : 0f;
                    float pitch = Mathf.Clamp(Mathf.Max(_rpm, 120f) / e.Rpms[i], 0.2f, 3f);
                    Set(_on[i], level * w * pull, pitch);
                    Set(_off[i], level * w * coast, pitch);
                }

                // The road, the wind and the tyres.
                float s = Mathf.Abs(speed);
                float onRoad = grounded / 4f;
                Set(_road, Mathf.Clamp01(s / 28f) * 0.32f * onRoad, 0.75f + 0.5f * Mathf.Clamp01(s / 40f));
                float windLevel = Mathf.Clamp01((s - 6f) / 40f);
                Set(_wind, windLevel * windLevel * 0.45f, 0.85f + 0.35f * Mathf.Clamp01(s / 50f));
                // Only a real slide is heard: a tyre just past its grip in a corner barely makes a sound.
                float squealTarget = onRoad > 0f ? Mathf.Clamp01((slide - 2.5f) / 7f) : 0f;
                _squealLevel = Mathf.Lerp(_squealLevel, squealTarget, 1f - Mathf.Exp(-(squealTarget > _squealLevel ? 10f : 6f) * dt));
                Set(_squeal, _squealLevel * 0.42f, 0.95f + 0.08f * _squealLevel);
            }

            internal string Describe()
                => _on == null ? "no sound" : $"engine {_rpm:0} rpm in gear {_gear + 1}, load {_load:0.00}, squeal {_squealLevel:0.00}";

            private static void Set(AudioSource source, float volume, float pitch)
            {
                if (!source.Exists())
                    return;
                source.volume = volume;
                source.pitch = pitch;
                // Silent loops are paused, so a few vehicles don't fill the game's voices.
                if (volume < 0.002f)
                {
                    if (source.isPlaying)
                        source.Pause();
                }
                else if (!source.isPlaying)
                    source.UnPause();
            }
        }
    }
}
