using System.Linq;
using System.Text;
using EeccStudio.Core.Bible;
using EeccStudio.Core.Graphics;
using EeccStudio.Core.Models;
using Xunit;

namespace EeccStudio.Core.Tests
{
    public class GraphicPresetCatalogTests
    {
        [Fact]
        public void Catalog_HasProSelectionAndLargeCatalogue()
        {
            Assert.True(GraphicPresetCatalog.ProStyles.Count() >= 60);
            Assert.True(GraphicPresetCatalog.Styles.Count >= 500);
            Assert.True(GraphicPresetCatalog.ProMotions.Count() >= 30);
            Assert.True(GraphicPresetCatalog.Motions.Count >= 200);
            Assert.True(GraphicPresetCatalog.ProShapes.Count() >= 30);
            Assert.True(GraphicPresetCatalog.Shapes.Count >= 100);
            Assert.True(GraphicPresetCatalog.TickerTemplates.Count >= 500);
        }

        [Fact]
        public void Catalog_IdsAndNamesAreUnique()
        {
            Assert.Equal(GraphicPresetCatalog.Styles.Count, GraphicPresetCatalog.Styles.Select(s => s.Id).Distinct().Count());
            Assert.Equal(GraphicPresetCatalog.Styles.Count, GraphicPresetCatalog.Styles.Select(s => s.Name).Distinct().Count());
            Assert.Equal(GraphicPresetCatalog.Motions.Count, GraphicPresetCatalog.Motions.Select(m => m.Id).Distinct().Count());
            Assert.Equal(GraphicPresetCatalog.Motions.Count, GraphicPresetCatalog.Motions.Select(m => m.Name).Distinct().Count());
            Assert.Equal(GraphicPresetCatalog.Shapes.Count, GraphicPresetCatalog.Shapes.Select(s => s.Id).Distinct().Count());
            Assert.Equal(GraphicPresetCatalog.TickerTemplates.Count, GraphicPresetCatalog.TickerTemplates.Select(t => t.Id).Distinct().Count());
        }

        [Fact]
        public void Catalog_StartsWithEeccBlue()
        {
            var first = GraphicPresetCatalog.Styles[0];
            Assert.True(first.IsPro);
            Assert.Contains("Bleu EECC", first.Name);
        }

        [Fact]
        public void Catalog_ReferencesResolve()
        {
            foreach (var tpl in GraphicPresetCatalog.TickerTemplates)
            {
                Assert.Equal(tpl.StylePresetId, GraphicPresetCatalog.FindStyle(tpl.StylePresetId, GraphicTextStyle.Classic).Id);
                Assert.Equal(tpl.MotionPresetId, GraphicPresetCatalog.FindMotion(tpl.MotionPresetId, GraphicMotion.Fade).Id);
                Assert.Equal(tpl.ShapePresetId, GraphicPresetCatalog.FindShape(tpl.ShapePresetId, GraphicShape.Rectangle).Id);
            }
            // Identifiants utilisés en dur par la régie.
            foreach (var id in new[] { "pro_broadcast_bleu_eecc", "pro_cartouche_bleu_eecc", "pro_verse_or_sacre" })
                Assert.Equal(id, GraphicPresetCatalog.FindStyle(id, GraphicTextStyle.Classic).Id);
            foreach (var id in new[] { "pro_broadcast", "pro_pop", "pro_fade", "pro_verse", "pro_cut" })
                Assert.Equal(id, GraphicPresetCatalog.FindMotion(id, GraphicMotion.Fade).Id);
            foreach (var id in new[] { "pro_lefttab", "pro_pill", "pro_rounded" })
                Assert.Equal(id, GraphicPresetCatalog.FindShape(id, GraphicShape.Rectangle).Id);
        }

        [Fact]
        public void Catalog_UnknownIdsFallBackGracefully()
        {
            Assert.NotNull(GraphicPresetCatalog.FindStyle("st_ancien_999", GraphicTextStyle.Verse));
            Assert.NotNull(GraphicPresetCatalog.FindMotion(null, GraphicMotion.Scroll));
            Assert.NotNull(GraphicPresetCatalog.FindShape("", GraphicShape.Ribbon));
        }

        [Fact]
        public void ExitMotion_MirrorsEntryAndStaysShort()
        {
            var source = new StudioSource { MotionPresetId = "pro_fade_slow" };
            var exit = GraphicPresetCatalog.FindExitMotion(source);
            Assert.Equal("fade", exit.Kind);
            Assert.True(exit.DurationMs <= 450);

            source.ExitMotionPresetId = "pro_wipe_left";
            Assert.Equal("wipe-left", GraphicPresetCatalog.FindExitMotion(source).Kind);
        }
    }

    public class OverlayMotionTests
    {
        [Theory]
        [InlineData("Linear")]
        [InlineData("SineInOut")]
        [InlineData("CubicOut")]
        [InlineData("QuintOut")]
        [InlineData("ExpoOut")]
        [InlineData("CircOut")]
        [InlineData("BackOut")]
        [InlineData("ElasticOut")]
        [InlineData("BounceOut")]
        public void Easing_StartsAtZeroEndsAtOne(string ease)
        {
            Assert.Equal(0, OverlayEase.Apply(ease, 0), 3);
            Assert.Equal(1, OverlayEase.Apply(ease, 1), 3);
        }

        [Fact]
        public void EveryKind_EndsFullyShownAfterEntry_AndHiddenAfterExit()
        {
            foreach (var (kind, _) in OverlayMotion.Kinds)
            {
                var shown = OverlayMotion.Evaluate(kind, "BackOut", 500, 600, exiting: false);
                Assert.Equal(1, shown.Alpha, 3);
                Assert.Equal(1, shown.ScaleX, 3);
                Assert.Equal(1, shown.ScaleY, 3);
                Assert.Equal(0, shown.OffsetX, 3);
                Assert.Equal(0, shown.OffsetY, 3);
                Assert.Equal(0, shown.RotateDeg, 3);
                Assert.Equal(1, shown.WipeVisible, 3);
                Assert.Equal(1, shown.TextReveal, 3);

                var hidden = OverlayMotion.Evaluate(kind, "BackOut", 500, 600, exiting: true);
                Assert.Equal(0, hidden.Alpha, 3);
            }
        }

        [Fact]
        public void Entry_DoesNotLoopForever()
        {
            // Ancien défaut : le fondu clignotait sans fin. Une fois l'entrée finie, l'état reste fixe.
            var a = OverlayMotion.Evaluate("fade", "SineInOut", 450, 5_000, exiting: false);
            var b = OverlayMotion.Evaluate("fade", "SineInOut", 450, 9_999, exiting: false);
            Assert.Equal(a.Alpha, b.Alpha);
            Assert.Equal(1, a.Alpha, 3);
        }

        [Fact]
        public void Wipe_RevealsProgressively()
        {
            var half = OverlayMotion.Evaluate("wipe-right", "Linear", 1000, 500, exiting: false);
            Assert.Equal(OverlayWipe.LeftToRight, half.Wipe);
            Assert.InRange(half.WipeVisible, 0.4, 0.6);
        }
    }

    public class OverlayGeometryTests
    {
        [Fact]
        public void EveryKind_ProducesPointsInsideTheBox()
        {
            const double w = 400, h = 120;
            foreach (var kind in OverlayGeometry.Kinds)
            {
                var points = OverlayGeometry.Build(kind, w, h, 14, 14);
                Assert.True(points.Length >= 3, kind);
                foreach (var p in points)
                {
                    Assert.InRange(p.X, -0.5, w + 0.5);
                    Assert.InRange(p.Y, -0.5, h + 0.5);
                }
            }
        }

        [Theory]
        [InlineData(600, 90)]   // bandeau
        [InlineData(120, 120)]  // badge
        [InlineData(90, 200)]   // boîte haute
        public void Outlines_Ornaments_AndAccents_StayInsideTheBox(double w, double h)
        {
            foreach (var kind in OverlayGeometry.Kinds)
            {
                var outline = OverlayGeometry.Build(kind, w, h, 14, 14);
                var all = outline
                    .Concat(OverlayGeometry.Ornaments(kind, w, h).SelectMany(o => o).SelectMany(c => c))
                    .Concat(OverlayGeometry.AccentStrips(kind, outline, AccentBarSide.Left, 6).SelectMany(s => s))
                    .Concat(OverlayGeometry.AccentStrips(kind, outline, AccentBarSide.TopBottom, 6).SelectMany(s => s));
                foreach (var p in all)
                {
                    Assert.True(p.X >= -0.5 && p.X <= w + 0.5 && p.Y >= -0.5 && p.Y <= h + 0.5, $"{kind} {w}x{h} : {p}");
                }
            }
        }

        [Theory]
        [InlineData(400, 80)]
        [InlineData(900, 80)]
        public void Medallion_KeepsItsShape_WhateverTheWidth(double w, double h)
        {
            var ring = OverlayGeometry.Ornaments("Star", w, h)[0][0];
            var width = ring.Max(p => p.X) - ring.Min(p => p.X);
            var height = ring.Max(p => p.Y) - ring.Min(p => p.Y);
            Assert.Equal(width, height, 3);
            Assert.True(ring.Max(p => p.X) <= h);
            Assert.True(OverlayGeometry.Insets("Star", w, h).Left >= h);
        }

        [Fact]
        public void PictureFrame_FillsTheWholeBox_WithoutOrnament()
        {
            var heart = OverlayGeometry.Build("Heart", 400, 100, picture: true);
            Assert.True(heart.Max(p => p.X) - heart.Min(p => p.X) > 300);
            Assert.Empty(OverlayGeometry.Ornaments("Heart", 400, 100, picture: true));
        }

        [Fact]
        public void LeftAccent_FollowsASlantedEdge()
        {
            var outline = OverlayGeometry.Build("Parallelogram", 400, 100, skewDeg: 20);
            var strip = Assert.Single(OverlayGeometry.AccentStrips("Parallelogram", outline, AccentBarSide.Left, 5));
            var top = strip.Where(p => p.Y < 1).Min(p => p.X);
            var bottom = strip.Where(p => p.Y > 99).Min(p => p.X);
            Assert.True(top - bottom > 30, $"haut {top}, bas {bottom}");
        }

        [Fact]
        public void TinyBox_DoesNotThrow()
        {
            foreach (var kind in OverlayGeometry.Kinds)
                Assert.NotEmpty(OverlayGeometry.Build(kind, 1, 1));
        }

        [Fact]
        public void Insets_LeaveRoomForText()
        {
            foreach (var kind in OverlayGeometry.Kinds)
            {
                var (l, t, r, b) = OverlayGeometry.Insets(kind, 400, 120, 14);
                Assert.True(l + r < 400, kind);
                Assert.True(t + b < 120, kind);
            }
        }
    }

    public class OverlayTextTests
    {
        [Fact]
        public void Clock_ReplacesToken()
        {
            var source = new StudioSource { Name = "Horloge", TextContent = "Il est {time}", DynamicKind = "clock" };
            var text = OverlayText.Resolve(source, new DateTime(2026, 12, 20, 9, 5, 0), null);
            Assert.Equal("Il est 09:05", text);
        }

        [Fact]
        public void Clock_WithoutText_ShowsOnlyTime()
        {
            var source = new StudioSource { Name = "Horloge", DynamicKind = "clock", ClockShowSeconds = true };
            Assert.Equal("09:05:07", OverlayText.Resolve(source, new DateTime(2026, 12, 20, 9, 5, 7), null));
        }

        [Fact]
        public void Countdown_StopsAtZero()
        {
            var now = new DateTime(2026, 12, 20, 9, 0, 0);
            var source = new StudioSource { Name = "Culte", TextContent = "Début dans {time}", DynamicKind = "countdown", CountdownTarget = now.AddMinutes(12).AddSeconds(5) };
            Assert.Equal("Début dans 12:05", OverlayText.Resolve(source, now, null));
            Assert.Equal("Début dans 00:00", OverlayText.Resolve(source, now.AddHours(1), null));
        }

        [Fact]
        public void Stopwatch_CountsFromStart()
        {
            var start = new DateTime(2026, 12, 20, 10, 0, 0);
            var source = new StudioSource { Name = "Prédication", DynamicKind = "stopwatch" };
            Assert.Equal("01:02:03", OverlayText.Resolve(source, start.AddHours(1).AddMinutes(2).AddSeconds(3), start));
        }

        [Fact]
        public void Reveal_CutsText()
        {
            Assert.Equal("", OverlayText.Reveal("Alléluia", 0));
            Assert.Equal("Alléluia", OverlayText.Reveal("Alléluia", 1));
            Assert.Equal("Allé", OverlayText.Reveal("Alléluia", 0.5));
        }
    }

    public class OverlayLifecycleTests
    {
        [Fact]
        public void HiddenSource_PlaysExitThenDisappears()
        {
            var life = new OverlayLifecycle();
            var source = new StudioSource { Type = SourceType.Text, MotionPresetId = "pro_fade" };

            var entries = life.Snapshot([(source, true)], 0);
            Assert.Single(entries);
            Assert.False(entries[0].Exiting);

            entries = life.Snapshot([(source, false)], 1000);
            Assert.Single(entries);
            Assert.True(entries[0].Exiting);

            entries = life.Snapshot([(source, false)], 5000);
            Assert.Empty(entries);
        }

        [Fact]
        public void RepaintingDoesNotReplayEntry()
        {
            var life = new OverlayLifecycle();
            var source = new StudioSource { Type = SourceType.Text };
            var first = life.Snapshot([(source, true)], 100);
            var again = life.Snapshot([(source, true)], 900);
            Assert.Equal(first[0].Since, again[0].Since);
        }
    }

    public class SceneFileOverlayTests
    {
        [Fact]
        public void PresetsAndDynamicTextSurviveSaveAndLoad()
        {
            var path = Path.Combine(Path.GetTempPath(), $"eecc_overlay_{Guid.NewGuid():N}.json");
            try
            {
                var target = new DateTime(2026, 12, 20, 9, 30, 0);
                var scene = new StudioScene("Culte");
                scene.Sources.Add(new StudioSource
                {
                    Name = "Décompte",
                    Type = SourceType.Text,
                    StylePresetId = "pro_neon_bleu_eecc",
                    MotionPresetId = "pro_pop",
                    ExitMotionPresetId = "pro_wipe_left",
                    ShapePresetId = "pro_hexagon",
                    TickerTemplateId = "tk_001",
                    DynamicKind = "countdown",
                    CountdownTarget = target,
                    ClockShowSeconds = true,
                });
                SceneCollectionFile.Save(path, [scene]);
                var loaded = SceneCollectionFile.Load(path).Single().Sources.Single();
                Assert.Equal("pro_neon_bleu_eecc", loaded.StylePresetId);
                Assert.Equal("pro_pop", loaded.MotionPresetId);
                Assert.Equal("pro_wipe_left", loaded.ExitMotionPresetId);
                Assert.Equal("pro_hexagon", loaded.ShapePresetId);
                Assert.Equal("tk_001", loaded.TickerTemplateId);
                Assert.Equal("countdown", loaded.DynamicKind);
                Assert.Equal(target, loaded.CountdownTarget);
                Assert.True(loaded.ClockShowSeconds);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        [Fact]
        public void Templates_RoundTrip()
        {
            var path = Path.Combine(Path.GetTempPath(), $"eecc_templates_{Guid.NewGuid():N}.json");
            try
            {
                var source = new StudioSource { Name = "Pasteur", Type = SourceType.Text, TextContent = "Pasteur principal", StylePresetId = "pro_glass_cyan" };
                OverlayTemplateStore.Save([OverlayTemplateStore.Capture("Nom du pasteur", source)], path);
                var template = OverlayTemplateStore.Load(path).Single();
                Assert.Equal("Nom du pasteur", template.Name);
                var created = OverlayTemplateStore.Instantiate(template);
                Assert.Equal("Pasteur principal", created.TextContent);
                Assert.Equal("pro_glass_cyan", created.StylePresetId);
                Assert.False(string.IsNullOrEmpty(created.Id));
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }
    }

    public class BibleLibraryTests
    {
        private const string MiniJson = """
        {
          "books": {
            "John": { "3": { "16": "Car Dieu a tant aimé le monde.", "17": "Dieu, en effet, n'a pas envoyé.", "1": "Il y avait un homme." },
                      "1": { "1": "Au commencement était la Parole." },
                      "2": { "1": "Trois jours après." } },
            "I Corinthians": { "1": { "1": "Paul, appelé." } },
            "Psalms": { "1": { "1": "Heureux l'homme." } }
          }
        }
        """;

        private static BibleLibrary Mini() => BibleLibrary.Load(new MemoryStream(Encoding.UTF8.GetBytes(MiniJson)));

        [Fact]
        public void LoadsBooksInCanonicalOrderWithFrenchNames()
        {
            var bible = Mini();
            Assert.Equal(new[] { "Psaumes", "Jean", "1 Corinthiens" }, bible.Books.Select(b => b.Name).ToArray());
        }

        [Fact]
        public void ChaptersAndVersesAreSortedNumerically()
        {
            var john = Mini().FindBook("Jean")!;
            Assert.Equal("Au commencement était la Parole.", john.Chapters[0][0]);
            Assert.Equal("Il y avait un homme.", john.Chapters[2][0]);
        }

        [Theory]
        [InlineData("Jean 3:16", "Jean", 3, 16, 16)]
        [InlineData("jean 3.16-17", "Jean", 3, 16, 17)]
        [InlineData("1 Co 1:1", "1 Corinthiens", 1, 1, 1)]
        [InlineData("Ps 1", "Psaumes", 1, 1, 1)]
        public void ParsesReferences(string input, string book, int chapter, int from, int to)
        {
            var passage = Mini().ParseReference(input);
            Assert.NotNull(passage);
            Assert.Equal(book, passage!.Book.Name);
            Assert.Equal(chapter, passage.Chapter);
            Assert.Equal(from, passage.FromVerse);
            Assert.Equal(to, passage.ToVerse);
        }

        [Fact]
        public void PassageTextAndReference()
        {
            var passage = Mini().ParseReference("Jean 3:16-17")!;
            Assert.Equal("Jean 3:16-17", passage.Reference);
            Assert.StartsWith("Car Dieu a tant aimé", passage.Text());
        }

        [Fact]
        public void SearchIgnoresAccentsAndCase()
        {
            var hits = Mini().Search("AIME monde");
            Assert.Single(hits);
            Assert.Equal("Jean 3:16", hits[0].Reference);
        }

        [Fact]
        public void RealLsgFile_LoadsAllBooks_WhenPresent()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            string? file = null;
            while (dir != null && file == null)
            {
                var candidate = Path.Combine(dir.FullName, "tv_mobile", "assets", "bible", "LSG.json");
                if (File.Exists(candidate))
                    file = candidate;
                dir = dir.Parent;
            }
            if (file == null)
                return; // Dépôt partiel : rien à vérifier.

            var bible = BibleLibrary.Load(file);
            Assert.Equal(66, bible.Books.Count);
            var passage = bible.ParseReference("Jean 3:16");
            Assert.NotNull(passage);
            Assert.Contains("Dieu", passage!.Text());
        }
    }
}
