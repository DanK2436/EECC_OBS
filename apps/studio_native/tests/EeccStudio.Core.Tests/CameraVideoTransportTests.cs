using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using EeccStudio.Core.Network;
using Xunit;

namespace EeccStudio.Core.Tests;

/// <summary>
/// Transport vidéo H.264 d'EECC Caméra : en-tête des paquets, découpage des JPEG rendus par ffmpeg,
/// règles d'entrée du décodeur et aiguillage dans le serveur caméra (avec un décodeur factice).
/// Le décodage réel par ffmpeg est vérifié dans <see cref="FfmpegH264DecoderTests"/>.
/// </summary>
public class CameraVideoTransportTests
{
    // Vecteur partagé avec apps/camera_mobile/test/video_packet_test.dart : les deux côtés
    // doivent produire et lire exactement ces octets.
    private static readonly byte[] SharedVector =
    {
        0x45, 0x56, 0x01, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x0F, 0x42, 0x40,
        0x00, 0x00, 0x01, 0x41, 0x9A,
    };

    [Fact]
    public void Packet_Header_IsTwelveBytesBigEndian_AndRoundTrips()
    {
        var payload = new byte[] { 0x00, 0x00, 0x00, 0x01, 0x65, 0xAA, 0xBB };
        var data = CameraVideoPacket.Encode(CameraVideoKind.H264KeyFrame, 0x0102030405060708, payload);

        Assert.Equal(CameraVideoPacket.HeaderLength + payload.Length, data.Length);
        Assert.Equal(new byte[] { 0x45, 0x56, 0x01, 0x02, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08 }, data[..12]);
        Assert.True(CameraVideoPacket.HasSignature(data));
        Assert.True(CameraVideoPacket.TryParse(data, out var packet));
        Assert.Equal(CameraVideoKind.H264KeyFrame, packet.Kind);
        Assert.Equal(0x0102030405060708, packet.TimestampUs);
        Assert.Equal(payload, packet.Payload.ToArray());
    }

    [Fact]
    public void Packet_SharedVector_MatchesThePhoneFormat()
    {
        var payload = new byte[] { 0x00, 0x00, 0x01, 0x41, 0x9A };
        Assert.Equal(SharedVector, CameraVideoPacket.Encode(CameraVideoKind.H264DeltaFrame, 1_000_000, payload));

        Assert.True(CameraVideoPacket.TryParse(SharedVector, out var packet));
        Assert.Equal(CameraVideoKind.H264DeltaFrame, packet.Kind);
        Assert.Equal(1_000_000, packet.TimestampUs);
        Assert.Equal(payload, packet.Payload.ToArray());
    }

    [Fact]
    public void Packet_JpegAndBrokenMessages_AreNotTakenForVideo()
    {
        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0x01 };
        Assert.False(CameraVideoPacket.HasSignature(jpeg));
        Assert.False(CameraVideoPacket.TryParse(jpeg, out _));

        var truncated = SharedVector[..11];
        Assert.True(CameraVideoPacket.HasSignature(truncated));
        Assert.False(CameraVideoPacket.TryParse(truncated, out _));

        var futureVersion = (byte[])SharedVector.Clone();
        futureVersion[2] = 2;
        Assert.True(CameraVideoPacket.HasSignature(futureVersion));
        Assert.False(CameraVideoPacket.TryParse(futureVersion, out _));

        var unknownKind = (byte[])SharedVector.Clone();
        unknownKind[3] = 9;
        Assert.False(CameraVideoPacket.TryParse(unknownKind, out _));

        var headerOnly = SharedVector[..12];
        Assert.True(CameraVideoPacket.TryParse(headerOnly, out var empty));
        Assert.True(empty.Payload.IsEmpty);
    }

    [Fact]
    public void AnnexB_ListsNalTypes_WithThreeAndFourByteStartCodes()
    {
        var stream = new byte[]
        {
            0x00, 0x00, 0x00, 0x01, 0x67, 0x42, 0x00, 0x1F,   // SPS
            0x00, 0x00, 0x00, 0x01, 0x68, 0xCE, 0x3C, 0x80,   // PPS
            0x00, 0x00, 0x01, 0x65, 0x88, 0x84, 0x00,         // IDR
        };
        Assert.Equal(new[] { 7, 8, 5 }, AnnexB.NalTypes(stream));
        Assert.True(AnnexB.Contains(stream, AnnexB.NalSps));
        Assert.False(AnnexB.Contains(stream, AnnexB.NalSlice));
        Assert.Empty(AnnexB.NalTypes(new byte[] { 0xFF, 0xD8, 0x00, 0x00 }));
    }

    [Fact]
    public void JpegSplitter_FindsEveryImage_WhateverTheChunking()
    {
        var first = SyntheticJpeg(0x11);
        var second = SyntheticJpeg(0x22);
        var stream = new byte[] { 0x78, 0x79, 0xFF, 0x7A }.Concat(first).Concat(second).ToArray();

        for (var split = 1; split < stream.Length; split++)
        {
            var splitter = new JpegStreamSplitter();
            var images = new List<byte[]>();
            splitter.Push(stream.AsSpan(0, split), images.Add);
            splitter.Push(stream.AsSpan(split), images.Add);
            Assert.Equal(2, images.Count);
            Assert.Equal(first, images[0]);
            Assert.Equal(second, images[1]);
        }

        var byteByByte = new JpegStreamSplitter();
        var collected = new List<byte[]>();
        foreach (var value in stream)
            byteByByte.Push(new[] { value }, collected.Add);
        Assert.Equal(new[] { first, second }, collected);
        Assert.Equal(2, byteByByte.ImagesEmitted);
    }

    [Fact]
    public void JpegSplitter_IgnoresEndMarkersInsideSegmentsAndCompressedData()
    {
        var image = SyntheticJpeg(0x33);
        // Le vecteur contient FF D9 dans un segment APP0 et dans une table : la coupure ne doit pas s'y faire.
        Assert.True(CountPairs(image, 0xFF, 0xD9) >= 3);

        var splitter = new JpegStreamSplitter();
        var images = new List<byte[]>();
        splitter.Push(image, images.Add);
        Assert.Single(images);
        Assert.Equal(image, images[0]);
    }

    [Fact]
    public void Gate_WaitsForAKeyFrameWithParameters_ThenFeedsFramesWithADelimiter()
    {
        var gate = new H264StreamGate();
        var config = new byte[] { 0, 0, 0, 1, 0x67, 0x42, 0, 0, 0, 1, 0x68, 0xCE };
        var idr = new byte[] { 0, 0, 0, 1, 0x65, 0x88 };
        var slice = new byte[] { 0, 0, 0, 1, 0x41, 0x9A };
        var delimiter = AnnexB.AccessUnitDelimiter.ToArray();

        var early = gate.Accept(Packet(CameraVideoKind.H264DeltaFrame, slice));
        Assert.Null(early.Data);
        Assert.True(early.NeedsKeyFrame);

        var keyWithoutParameters = new H264StreamGate().Accept(Packet(CameraVideoKind.H264KeyFrame, idr));
        Assert.Null(keyWithoutParameters.Data);
        Assert.True(keyWithoutParameters.NeedsKeyFrame);

        Assert.Null(gate.Accept(Packet(CameraVideoKind.H264Config, config)).Data);
        var key = gate.Accept(Packet(CameraVideoKind.H264KeyFrame, idr));
        Assert.Equal(config.Concat(idr).Concat(delimiter).ToArray(), key.Data);
        Assert.False(gate.WaitingForKeyFrame);

        var delta = gate.Accept(Packet(CameraVideoKind.H264DeltaFrame, slice));
        Assert.Equal(slice.Concat(delimiter).ToArray(), delta.Data);
        Assert.False(delta.NeedsKeyFrame);

        // Une image clé qui porte déjà ses paramètres n'est pas doublée.
        var keyWithParameters = config.Concat(idr).ToArray();
        Assert.Equal(keyWithParameters.Concat(delimiter).ToArray(), gate.Accept(Packet(CameraVideoKind.H264KeyFrame, keyWithParameters)).Data);

        // Retard : les images intermédiaires attendent la prochaine image clé.
        gate.SkipToNextKeyFrame();
        Assert.Null(gate.Accept(Packet(CameraVideoKind.H264DeltaFrame, slice)).Data);
        Assert.NotNull(gate.Accept(Packet(CameraVideoKind.H264KeyFrame, idr)).Data);
        Assert.NotNull(gate.Accept(Packet(CameraVideoKind.H264DeltaFrame, slice)).Data);

        // Mêmes paramètres : rien à relancer. Autres paramètres (autre définition) : relance de ffmpeg.
        Assert.False(gate.Accept(Packet(CameraVideoKind.H264Config, config)).RestartDecoder);
        var otherConfig = new byte[] { 0, 0, 0, 1, 0x67, 0x64, 0, 0, 0, 1, 0x68, 0xEE };
        var restart = gate.Accept(Packet(CameraVideoKind.H264Config, otherConfig));
        Assert.True(restart.RestartDecoder);
        gate.ResetDecoder();
        Assert.Null(gate.Accept(Packet(CameraVideoKind.H264DeltaFrame, slice)).Data);
        Assert.Equal(otherConfig.Concat(idr).Concat(delimiter).ToArray(), gate.Accept(Packet(CameraVideoKind.H264KeyFrame, idr)).Data);
    }

    [Fact]
    public void FfmpegArguments_AreLowLatencyH264In_JpegOut()
    {
        var arguments = string.Join(' ', FfmpegH264CameraDecoder.BuildArguments());
        Assert.Contains("-fflags nobuffer -flags low_delay -probesize 32 -analyzeduration 0 -f h264 -i pipe:0", arguments);
        Assert.Contains("-c:v mjpeg -q:v 3", arguments);
        Assert.EndsWith("-f image2pipe pipe:1", arguments);
        Assert.Contains("-pix_fmt yuvj420p", arguments);
        Assert.Contains("-strict unofficial", string.Join(' ', FfmpegH264CameraDecoder.BuildArguments(1)));
    }

    [Fact]
    public async Task Server_NegotiatesH264_RoutesPacketsToTheDecoder_AndKeepsJpeg()
    {
        var factory = new FakeDecoderFactory();
        using var server = Start(factory.Create);
        var ticket = server.IssuePairingTicket("EECC Studio", "10.8.0.4");
        var frames = new ConcurrentQueue<byte[]>();
        server.OnCameraFrameReceived += (_, frame) => frames.Enqueue(frame);

        using var socket = await Connect(server.ListeningPort);
        await SendText(socket, HandshakeJson(ticket.Token, new[] { "h264", "jpeg" }));
        var ack = JsonDocument.Parse(await ReceiveText(socket)).RootElement;
        Assert.Equal("handshake_ack", ack.GetProperty("type").GetString());
        Assert.Equal("h264", ack.GetProperty("video_transport").GetString());
        Assert.Equal("h264", server.ConnectedCameras["Cam-1"].VideoTransport);
        Assert.True(server.ConnectedCameras["Cam-1"].AnnouncedH264);

        // Un paquet H.264 va au décodeur, pas dans les images JPEG.
        var key = CameraVideoPacket.Encode(CameraVideoKind.H264KeyFrame, 33_333, new byte[] { 0, 0, 0, 1, 0x67, 0, 0, 0, 1, 0x65, 0x88 });
        await socket.SendAsync(key, WebSocketMessageType.Binary, true, CancellationToken.None);
        await WaitUntilAsync(() => factory.Decoders.Count == 1 && factory.Decoders[0].Packets.Count == 1);
        var decoder = factory.Decoders[0];
        Assert.Equal("Cam-1", decoder.Slot);
        Assert.Equal(CameraVideoKind.H264KeyFrame, decoder.Packets.Single().Kind);
        Assert.Equal(33_333, decoder.Packets.Single().TimestampUs);
        Assert.Null(server.GetCameraFrame("Cam-1"));

        // Une image décodée suit le chemin des JPEG : aperçu, programme, MJPEG local.
        var decoded = new byte[] { 0xFF, 0xD8, 0x01, 0x02, 0xFF, 0xD9 };
        decoder.Callbacks.OnJpeg(decoded);
        Assert.Equal(decoded, server.GetCameraFrame("Cam-1"));
        await WaitUntilAsync(() => frames.Count == 1);

        // Le JPEG direct reste accepté sur la même connexion.
        var jpeg = new byte[] { 0xFF, 0xD8, 0xEE, 0xC1, 0x0A, 0x01 };
        await socket.SendAsync(jpeg, WebSocketMessageType.Binary, true, CancellationToken.None);
        await WaitUntilAsync(() => frames.Count == 2);
        Assert.Equal(jpeg, server.GetCameraFrame("Cam-1"));
        Assert.Single(factory.Decoders);

        // Demandes d'image clé : une seule par seconde au plus.
        decoder.Callbacks.OnKeyFrameNeeded();
        decoder.Callbacks.OnKeyFrameNeeded();
        var request = JsonDocument.Parse(await ReceiveText(socket)).RootElement;
        Assert.Equal("key_frame_request", request.GetProperty("type").GetString());

        // Échec du décodeur : le téléphone est prié de repasser en JPEG.
        decoder.Callbacks.OnFailed("essai");
        var fallback = JsonDocument.Parse(await ReceiveText(socket)).RootElement;
        Assert.Equal("video_transport", fallback.GetProperty("type").GetString());
        Assert.Equal("jpeg", fallback.GetProperty("transport").GetString());
        await WaitUntilAsync(() => decoder.Disposed);
        Assert.Equal("jpeg", server.ConnectedCameras["Cam-1"].VideoTransport);

        // Après l'échec, d'autres paquets H.264 ne relancent pas de décodeur.
        await socket.SendAsync(key, WebSocketMessageType.Binary, true, CancellationToken.None);
        await socket.SendAsync(jpeg, WebSocketMessageType.Binary, true, CancellationToken.None);
        await WaitUntilAsync(() => frames.Count == 3);
        Assert.Single(factory.Decoders);
    }

    [Fact]
    public async Task Server_StaysOnJpeg_ForOldPhones_AndWithoutDecoder()
    {
        var factory = new FakeDecoderFactory();
        using (var server = Start(factory.Create))
        {
            var ticket = server.IssuePairingTicket("EECC Studio", "10.8.0.4");
            using var socket = await Connect(server.ListeningPort);
            await SendText(socket, HandshakeJson(ticket.Token, codecs: null));
            var ack = JsonDocument.Parse(await ReceiveText(socket)).RootElement;
            Assert.Equal("jpeg", ack.GetProperty("video_transport").GetString());
            Assert.False(server.ConnectedCameras["Cam-1"].AnnouncedH264);
        }

        using (var server = Start(factory: null))
        {
            var ticket = server.IssuePairingTicket("EECC Studio", "10.8.0.4");
            using var socket = await Connect(server.ListeningPort);
            await SendText(socket, HandshakeJson(ticket.Token, new[] { "h264", "jpeg" }));
            var ack = JsonDocument.Parse(await ReceiveText(socket)).RootElement;
            Assert.Equal("jpeg", ack.GetProperty("video_transport").GetString());

            // Un téléphone qui enverrait quand même du H.264 est prié de repasser en JPEG.
            var key = CameraVideoPacket.Encode(CameraVideoKind.H264KeyFrame, 0, new byte[] { 0, 0, 0, 1, 0x65 });
            await socket.SendAsync(key, WebSocketMessageType.Binary, true, CancellationToken.None);
            var fallback = JsonDocument.Parse(await ReceiveText(socket)).RootElement;
            Assert.Equal("video_transport", fallback.GetProperty("type").GetString());
            Assert.Equal("jpeg", fallback.GetProperty("transport").GetString());
            Assert.Null(server.GetCameraFrame("Cam-1"));
        }

        Assert.Empty(factory.Decoders);
    }

    [Fact]
    public async Task Server_DisposesTheDecoder_WhenThePhoneDisconnects()
    {
        var factory = new FakeDecoderFactory();
        using var server = Start(factory.Create);
        var ticket = server.IssuePairingTicket("EECC Studio", "10.8.0.4");
        var gone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.OnCameraDisconnected += _ => gone.TrySetResult();

        var socket = await Connect(server.ListeningPort);
        await SendText(socket, HandshakeJson(ticket.Token, new[] { "h264" }));
        await ReceiveText(socket);
        var key = CameraVideoPacket.Encode(CameraVideoKind.H264KeyFrame, 0, new byte[] { 0, 0, 0, 1, 0x67, 0, 0, 0, 1, 0x65 });
        await socket.SendAsync(key, WebSocketMessageType.Binary, true, CancellationToken.None);
        await WaitUntilAsync(() => factory.Decoders.Count == 1);
        var decoder = factory.Decoders[0];

        socket.Dispose();
        await gone.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await WaitUntilAsync(() => decoder.Disposed);

        // Une image décodée qui arrive après la coupure n'est pas rangée.
        decoder.Callbacks.OnJpeg(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
        Assert.Null(server.GetCameraFrame("Cam-1"));
    }

    private static CameraVideoPacket Packet(CameraVideoKind kind, byte[] payload) =>
        new(kind, 0, payload);

    /// <summary>
    /// JPEG synthétique mais structuré comme un vrai : SOI, APP0 et table contenant FF D9,
    /// SOS, données compressées avec octet bourré (FF 00), marqueur de reprise (FF D0), remplissage, EOI.
    /// </summary>
    private static byte[] SyntheticJpeg(byte marker) => new byte[]
    {
        0xFF, 0xD8,
        0xFF, 0xE0, 0x00, 0x08, 0x4A, 0x46, 0xFF, 0xD9, 0x00, marker,
        0xFF, 0xDB, 0x00, 0x05, 0xFF, 0xD9, 0x11,
        0xFF, 0xC0, 0x00, 0x05, 0x08, 0x00, 0x10,
        0xFF, 0xDA, 0x00, 0x08, 0x01, 0x01, 0x00, 0x00, 0x3F, 0x00,
        0x12, marker, 0xFF, 0x00, 0x56, 0xFF, 0xD0, 0x78, 0xFF, 0x00, 0xD9,
        0xFF, 0xFF, 0xD9,
    };

    private static int CountPairs(byte[] data, byte first, byte second)
    {
        var count = 0;
        for (var i = 0; i + 1 < data.Length; i++)
        {
            if (data[i] == first && data[i + 1] == second)
                count++;
        }

        return count;
    }

    private static CameraServer Start(Func<string, CameraVideoDecoderCallbacks, ICameraVideoDecoder>? factory)
    {
        var server = new CameraServer(0) { VideoDecoderFactory = factory };
        Assert.True(server.TryStart(out var detail), detail);
        return server;
    }

    private static string HandshakeJson(string token, string[]? codecs)
    {
        var handshake = new Dictionary<string, object>
        {
            ["type"] = "handshake",
            ["role"] = "camera_source",
            ["token"] = token,
            ["reconnect"] = false,
            ["display_name"] = "Téléphone H.264",
            ["device_model"] = "SYNTHETIC_TEST_CLIENT",
            ["device_id"] = "synthetic-h264",
        };
        if (codecs != null)
            handshake["video_codecs"] = codecs;
        return JsonSerializer.Serialize(handshake);
    }

    private static async Task<ClientWebSocket> Connect(int port)
    {
        var socket = new ClientWebSocket();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/camera/control"), timeout.Token);
        return socket;
    }

    private static Task SendText(ClientWebSocket socket, string json) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);

    private static async Task<string> ReceiveText(ClientWebSocket socket)
    {
        var buffer = new byte[8192];
        using var message = new MemoryStream();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, timeout.Token);
            if (result.MessageType == WebSocketMessageType.Close)
                throw new InvalidOperationException("Le serveur a fermé le socket sans message.");
            message.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);

        return Encoding.UTF8.GetString(message.ToArray());
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return;
            await Task.Delay(20);
        }

        throw new TimeoutException("La condition attendue n'a pas été atteinte.");
    }

    private sealed class FakeDecoderFactory
    {
        private readonly object _gate = new();
        private readonly List<FakeDecoder> _decoders = new();

        public IReadOnlyList<FakeDecoder> Decoders
        {
            get
            {
                lock (_gate)
                    return _decoders.ToList();
            }
        }

        public ICameraVideoDecoder Create(string slot, CameraVideoDecoderCallbacks callbacks)
        {
            var decoder = new FakeDecoder(slot, callbacks);
            lock (_gate)
                _decoders.Add(decoder);
            return decoder;
        }
    }

    private sealed class FakeDecoder : ICameraVideoDecoder
    {
        private readonly ConcurrentQueue<CameraVideoPacket> _packets = new();

        public FakeDecoder(string slot, CameraVideoDecoderCallbacks callbacks)
        {
            Slot = slot;
            Callbacks = callbacks;
        }

        public string Slot { get; }
        public CameraVideoDecoderCallbacks Callbacks { get; }
        public IReadOnlyCollection<CameraVideoPacket> Packets => _packets.ToArray();
        public volatile bool Disposed;

        public void Push(CameraVideoPacket packet) => _packets.Enqueue(packet);

        public void Dispose() => Disposed = true;
    }
}
