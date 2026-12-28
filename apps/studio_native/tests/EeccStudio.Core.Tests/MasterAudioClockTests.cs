using System.Diagnostics;
using EeccStudio.Core.Audio;
using Xunit;

namespace EeccStudio.Core.Tests;

/// <summary>
/// Bus master lu par plusieurs sorties à la fois (direct EECC TV et enregistrement, par exemple) :
/// le mélange avance une seule fois, au rythme réel, et chaque sortie reçoit tout le son.
/// Le son est synthétique : un compteur, pour voir le moindre trou ou la moindre répétition.
/// </summary>
[Collection(MasterAudioClockCollection.Name)]
public class MasterAudioClockTests
{
    private const int Rate = ProgramAudioMix.SampleRate;
    private const int Block = Rate / 10; // 100 ms, comme les sorties de la régie
    private const int Reads = 20; // 2 s par sortie
    private const int Lead = Rate / 2; // la source garde 500 ms d'avance (tampon d'un téléphone)
    private const int Chunk = Rate / 100; // la source envoie des paquets de 10 ms

    [Fact]
    public void Deux_sorties_sur_deux_fils_recoivent_tout_le_son()
    {
        var mix = new ProgramAudioMix();
        using var stop = new CancellationTokenSource();
        using var primed = new ManualResetEventSlim();
        Exception? producerError = null;

        // La source : un compteur qui ne vaut jamais 0, envoyé au rythme réel avec 500 ms d'avance.
        var producer = new Thread(() =>
        {
            try
            {
                var clock = Stopwatch.StartNew();
                long sent = 0;
                var chunk = new short[Chunk * 2];
                while (!stop.IsCancellationRequested)
                {
                    var target = Lead + (long)(clock.Elapsed.TotalSeconds * Rate);
                    while (sent < target)
                    {
                        for (var i = 0; i < Chunk; i++)
                        {
                            var value = ValueOf(sent + i);
                            chunk[i * 2] = value;
                            chunk[(i * 2) + 1] = value;
                        }

                        mix.Submit("telephone", chunk);
                        sent += Chunk;
                    }

                    primed.Set();
                    Thread.Sleep(5);
                }
            }
            catch (Exception ex)
            {
                producerError = ex;
                primed.Set();
            }
        })
        { IsBackground = true, Name = "source" };
        producer.Start();
        Assert.True(primed.Wait(TimeSpan.FromSeconds(5)), "La source n'a pas démarré.");

        // Deux sorties, chacune sur son fil, qui lisent 100 ms toutes les 100 ms (comme le relais EECC TV).
        using var start = new Barrier(2);
        var outputs = new short[2][];
        var readerErrors = new Exception?[2];
        var readers = Enumerable.Range(0, 2).Select(index => new Thread(() =>
        {
            try
            {
                var output = new short[Reads * Block * 2];
                start.SignalAndWait();
                var clock = Stopwatch.StartNew();
                for (var i = 0; i < Reads; i++)
                {
                    var pcm = mix.Render(Block);
                    Buffer.BlockCopy(pcm, 0, output, i * Block * 4, pcm.Length);
                    var wait = ((i + 1) * 100) - clock.ElapsedMilliseconds;
                    if (wait > 0)
                        Thread.Sleep((int)wait);
                }

                outputs[index] = output;
            }
            catch (Exception ex)
            {
                readerErrors[index] = ex;
            }
        })
        { IsBackground = true, Name = $"sortie {index + 1}" }).ToList();
        readers.ForEach(thread => thread.Start());
        foreach (var thread in readers)
            Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Une sortie est restée bloquée.");
        stop.Cancel();
        Assert.True(producer.Join(TimeSpan.FromSeconds(5)), "La source ne s'est pas arrêtée.");

        Assert.Null(producerError);
        Assert.All(readerErrors, error => Assert.Null(error));
        for (var index = 0; index < outputs.Length; index++)
            AssertWholeSound(outputs[index], $"sortie {index + 1}");
    }

    /// <summary>Le compteur doit se suivre sans trou (0), sans saut et sans répétition, sur les deux voies.</summary>
    private static void AssertWholeSound(short[]? output, string name)
    {
        Assert.NotNull(output);
        var frames = output!.Length / 2;
        for (var k = 0; k < frames; k++)
        {
            var left = output[k * 2];
            var right = output[(k * 2) + 1];
            if (left == 0)
                Assert.Fail($"{name} : trou dans le son à {k * 1000L / Rate} ms (image {k}).");
            if (left != right)
                Assert.Fail($"{name} : voies gauche et droite différentes à l'image {k}.");
            if (k == 0)
                continue;
            var expected = Next(output[(k - 1) * 2]);
            if (left != expected)
                Assert.Fail($"{name} : son haché à {k * 1000L / Rate} ms (image {k}) : {left} au lieu de {expected}.");
        }
    }

    private static short ValueOf(long frame) => (short)(1 + (frame % 30000));

    private static short Next(short value) => value == 30000 ? (short)1 : (short)(value + 1);
}

/// <summary>Les essais en temps réel passent seuls, après les autres : moins de gigue sur la machine de CI.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MasterAudioClockCollection
{
    public const string Name = "Horloge du bus audio";
}
