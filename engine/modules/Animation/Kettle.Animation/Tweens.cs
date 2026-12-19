using System;

namespace Kettle.Animation
{
    /// <summary>
    /// Runs simple value tweens: each one eases a float from one value to another over time and hands it to a
    /// callback. Tweens live in a fixed pool that only grows when it is full, so updating never allocates.
    /// </summary>
    public sealed class Tweens
    {
        struct Slot
        {
            public int Id;
            public float From, To, Duration, Delay, Elapsed;
            public EaseKind Ease;
            public Action<float> Apply;
            public bool Loop, Live;
            public int Born;
        }

        Slot[] _slots;
        int _active, _nextId = 1, _frame, _searchFrom;

        public Tweens(int capacity = 32) { _slots = new Slot[Math.Max(1, capacity)]; }

        /// <summary>Number of tweens running (including ones still in their delay).</summary>
        public int Active => _active;

        /// <summary>
        /// Starts a tween and returns its id (never 0). After <paramref name="delay"/> seconds the value goes from
        /// <paramref name="from"/> to <paramref name="to"/> over <paramref name="duration"/> seconds, shaped by
        /// <paramref name="ease"/>; <paramref name="apply"/> gets the value every update. A looping tween restarts
        /// from <paramref name="from"/> (without the delay) until cancelled; others finish by applying
        /// <paramref name="to"/>. A tween added during <see cref="Update"/> starts on the next update.
        /// </summary>
        public int Add(float from, float to, float duration, EaseKind ease, Action<float> apply, float delay = 0f, bool loop = false)
        {
            if (apply == null) throw new ArgumentNullException(nameof(apply));
            int i = FindFree();
            int id = _nextId++;
            if (_nextId <= 0) _nextId = 1;
            _slots[i] = new Slot
            {
                Id = id, From = from, To = to, Duration = duration, Delay = delay, Elapsed = 0f,
                Ease = ease, Apply = apply, Loop = loop, Live = true, Born = _frame,
            };
            _active++;
            return id;
        }

        int FindFree()
        {
            int n = _slots.Length;
            for (int k = 0; k < n; k++)
            {
                int i = (_searchFrom + k) % n;
                if (!_slots[i].Live) { _searchFrom = i + 1; return i; }
            }
            Array.Resize(ref _slots, n * 2);
            _searchFrom = n + 1;
            return n;
        }

        /// <summary>Stops a tween without applying anything more. Returns false if it had already finished.</summary>
        public bool Cancel(int id)
        {
            for (int i = 0; i < _slots.Length; i++)
            {
                if (_slots[i].Live && _slots[i].Id == id)
                {
                    _slots[i].Live = false; _slots[i].Apply = null; _active--;
                    return true;
                }
            }
            return false;
        }

        /// <summary>Stops every tween.</summary>
        public void Clear()
        {
            for (int i = 0; i < _slots.Length; i++) { _slots[i].Live = false; _slots[i].Apply = null; }
            _active = 0;
        }

        /// <summary>Advances every tween by <paramref name="dt"/> seconds and applies their values.</summary>
        public void Update(float dt)
        {
            _frame++;
            for (int i = 0; i < _slots.Length; i++)
            {
                // Re-read the array each time round: a callback may add tweens and grow it.
                ref Slot s = ref _slots[i];
                if (!s.Live || s.Born == _frame) continue;
                s.Elapsed += dt;
                float t = s.Elapsed - s.Delay;
                if (t < 0f) continue;
                float u;
                bool done = false;
                if (s.Duration <= 0f) { u = 1f; done = true; }
                else
                {
                    u = t / s.Duration;
                    if (u >= 1f)
                    {
                        if (s.Loop)
                        {
                            float r = t % s.Duration;
                            s.Elapsed = s.Delay + r;
                            u = r / s.Duration;
                        }
                        else { u = 1f; done = true; }
                    }
                }
                float v = s.From + (s.To - s.From) * Ease.Apply(s.Ease, u);
                Action<float> apply = s.Apply;
                if (done) { s.Live = false; s.Apply = null; _active--; }
                apply(v);
            }
        }
    }
}
