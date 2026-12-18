namespace BoomerangFuOnline.Net
{
    // 常态按固定节奏发送，按下、松开和转向不等下一次定时发送。
    internal struct InputDispatch
    {
        private InputFrame _last;
        private float _remaining;

        internal bool Due(InputFrame current, float delta, float interval)
        {
            bool periodic = NetworkClock.Due(ref _remaining, delta, interval);
            var a = _last.Move;
            var b = current.Move;
            bool moving = b.x * b.x + b.y * b.y > 0.01f;
            bool wasMoving = a.x * a.x + a.y * a.y > 0.01f;
            bool change = moving != wasMoving || moving && a.x * b.x + a.y * b.y <= 0f ||
                current.Dash || current.Attack || current.Throw ||
                current.ThrowHeld != _last.ThrowHeld || current.Retrieving != _last.Retrieving ||
                current.Wave != _last.Wave;
            if (!periodic && !change) return false;
            _last = current;
            return true;
        }
    }
}
