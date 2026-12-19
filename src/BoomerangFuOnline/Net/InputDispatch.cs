namespace BoomerangFuOnline.Net
{
    // 常态按固定节奏发送，按下、松开和转向不等下一次定时发送。
    internal struct InputDispatch
    {
        private InputFrame _last;
        private float _remaining;

        // 房主已处理瞬时动作时，提前使用下一个快照名额。最多提前半个周期，不额外累积发送量。
        internal static bool SnapshotDue(ref float remaining, float delta, float interval, bool action)
        {
            if (NetworkClock.Due(ref remaining, delta, interval)) return true;
            if (!action || remaining > interval * 0.5f + 0.000001f) return false;
            remaining += interval;
            return true;
        }

        internal bool Due(InputFrame current, float delta, float interval)
        {
            bool periodic = NetworkClock.Due(ref _remaining, delta, interval);
            var a = _last.Move;
            var b = current.Move;
            bool moving = b.x * b.x + b.y * b.y > 0.01f;
            bool wasMoving = a.x * a.x + a.y * a.y > 0.01f;
            // 键盘从单方向切到斜向只有 45 度。按夹角判断，避免把摇杆长度抖动也当成转向。
            float dot = a.x * b.x + a.y * b.y;
            bool turn = moving && wasMoving && (dot <= 0f ||
                dot * dot <= 0.50001f * (a.x * a.x + a.y * a.y) * (b.x * b.x + b.y * b.y));
            bool change = moving != wasMoving || turn ||
                current.Dash || current.Attack || current.Throw ||
                current.ThrowHeld != _last.ThrowHeld || current.Retrieving != _last.Retrieving ||
                current.Wave != _last.Wave;
            if (!periodic && !change) return false;
            _last = current;
            return true;
        }
    }
}
