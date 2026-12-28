namespace EeccStudio.Core.Network;

/// <summary>
/// Découpe en images JPEG complètes le flux continu d'images collées (sortie <c>image2pipe</c> de ffmpeg).
/// <para>
/// On suit vraiment la structure JPEG : les segments à longueur (APPn, DQT, DHT, SOF, SOS…) sont
/// sautés d'un bloc, puis dans les données compressées 0xFF 0x00 (octet bourré) et 0xFF 0xD0-D7
/// (marqueurs de reprise) sont ignorés. Une suite 0xFF 0xD9 présente par hasard dans une table
/// ou une métadonnée ne coupe donc pas l'image.
/// </para>
/// </summary>
public sealed class JpegStreamSplitter
{
    /// <summary>Au-delà, le flux est jugé corrompu et on resynchronise sur le prochain début d'image.</summary>
    public const int MaxImageBytes = 32 * 1024 * 1024;

    private byte[] _buffer = new byte[256 * 1024];
    private int _length;
    private int _position;      // prochain octet à analyser dans l'image en cours
    private bool _inImage;      // un marqueur de début d'image (FF D8) a été trouvé en tête du tampon
    private bool _inEntropy;    // on est dans les données compressées qui suivent un SOS

    public long ImagesEmitted { get; private set; }

    public void Push(ReadOnlySpan<byte> data, Action<byte[]> onImage)
    {
        if (data.IsEmpty)
            return;
        Append(data);
        while (ExtractOne(onImage))
        {
        }

        if (_length > MaxImageBytes)
            Reset();
    }

    public void Reset()
    {
        _length = 0;
        _position = 0;
        _inImage = false;
        _inEntropy = false;
    }

    private void Append(ReadOnlySpan<byte> data)
    {
        if (_length + data.Length > _buffer.Length)
        {
            var size = _buffer.Length;
            while (size < _length + data.Length)
                size *= 2;
            Array.Resize(ref _buffer, size);
        }

        data.CopyTo(_buffer.AsSpan(_length));
        _length += data.Length;
    }

    /// <summary>Retourne vrai si une image a été extraite (il peut en rester d'autres dans le tampon).</summary>
    private bool ExtractOne(Action<byte[]> onImage)
    {
        if (!_inImage)
        {
            var start = IndexOfStartOfImage();
            if (start < 0)
            {
                // Garder un éventuel 0xFF final : il peut être le début d'un FF D8 coupé en deux.
                var keep = _length > 0 && _buffer[_length - 1] == 0xFF ? 1 : 0;
                Discard(_length - keep);
                return false;
            }

            Discard(start);
            _inImage = true;
            _inEntropy = false;
            _position = 2;
        }

        while (true)
        {
            if (_inEntropy)
            {
                // Données compressées : chercher un vrai marqueur.
                while (_position + 1 < _length)
                {
                    if (_buffer[_position] != 0xFF)
                    {
                        _position++;
                        continue;
                    }

                    var next = _buffer[_position + 1];
                    if (next == 0x00 || (next >= 0xD0 && next <= 0xD7))
                    {
                        _position += 2;
                        continue;
                    }

                    if (next == 0xFF)
                    {
                        _position++;
                        continue;
                    }

                    _inEntropy = false;
                    break;
                }

                if (_inEntropy)
                    return false; // il manque des octets
            }

            // Lecture d'un marqueur à _position.
            if (_position + 1 >= _length)
                return false;
            if (_buffer[_position] != 0xFF)
            {
                // Structure invalide : on abandonne cette image et on cherche le début suivant.
                Discard(1);
                _inImage = false;
                return true;
            }

            var marker = _buffer[_position + 1];
            if (marker == 0xFF)
            {
                _position++; // octet de remplissage
                continue;
            }

            if (marker == 0xD9)
            {
                var end = _position + 2;
                var image = _buffer.AsSpan(0, end).ToArray();
                Discard(end);
                _inImage = false;
                ImagesEmitted++;
                onImage(image);
                return true;
            }

            if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD8))
            {
                _position += 2; // marqueur sans longueur
                continue;
            }

            if (_position + 3 >= _length)
                return false;
            var segmentLength = (_buffer[_position + 2] << 8) | _buffer[_position + 3];
            if (segmentLength < 2)
            {
                Discard(1);
                _inImage = false;
                return true;
            }

            if (_position + 2 + segmentLength > _length)
                return false;
            _position += 2 + segmentLength;
            if (marker == 0xDA)
                _inEntropy = true;
        }
    }

    private int IndexOfStartOfImage()
    {
        for (var i = 0; i + 1 < _length; i++)
        {
            if (_buffer[i] == 0xFF && _buffer[i + 1] == 0xD8)
                return i;
        }

        return -1;
    }

    private void Discard(int count)
    {
        if (count <= 0)
            return;
        if (count >= _length)
        {
            _length = 0;
            _position = 0;
            return;
        }

        Buffer.BlockCopy(_buffer, count, _buffer, 0, _length - count);
        _length -= count;
        _position = Math.Max(0, _position - count);
    }
}
