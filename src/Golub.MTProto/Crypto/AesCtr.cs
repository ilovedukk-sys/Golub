namespace Golub.MTProto
{
    /// <summary>AES-256-CTR с сохранением состояния: поток продолжается от вызова к вызову.</summary>
    internal sealed class AesCtr
    {
        private readonly Aes256 _aes;
        private readonly byte[] _keyStream = new byte[16];
        private uint _c0, _c1, _c2, _c3;
        private int _used = 16;

        public AesCtr(byte[] key, byte[] iv)
        {
            _aes = new Aes256(key, true);
            _c0 = Aes256.Load(iv, 0);
            _c1 = Aes256.Load(iv, 4);
            _c2 = Aes256.Load(iv, 8);
            _c3 = Aes256.Load(iv, 12);
        }

        public void Transform(byte[] data, int offset, int count)
        {
            for (var end = offset + count; offset < end; offset++)
            {
                if (_used == 16)
                    NextBlock();
                data[offset] ^= _keyStream[_used++];
            }
        }

        private void NextBlock()
        {
            uint a = _c0, b = _c1, c = _c2, d = _c3;
            _aes.Encrypt(ref a, ref b, ref c, ref d);
            Aes256.Store(_keyStream, 0, a);
            Aes256.Store(_keyStream, 4, b);
            Aes256.Store(_keyStream, 8, c);
            Aes256.Store(_keyStream, 12, d);
            _used = 0;
            if (++_c3 == 0 && ++_c2 == 0 && ++_c1 == 0)
                ++_c0;
        }
    }
}
