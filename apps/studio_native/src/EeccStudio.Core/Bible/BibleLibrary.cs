using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace EeccStudio.Core.Bible
{
    public sealed record BibleBook(string Key, string Name, bool NewTestament, IReadOnlyList<string[]> Chapters)
    {
        public override string ToString() => Name;
    }

    public sealed record BibleVerseHit(BibleBook Book, int Chapter, int Verse, string Text)
    {
        public string Reference => $"{Book.Name} {Chapter}:{Verse}";
        public override string ToString() => $"{Reference} — {Text}";
    }

    /// <summary>Passage choisi : un ou plusieurs versets consécutifs d'un chapitre.</summary>
    public sealed record BiblePassage(BibleBook Book, int Chapter, int FromVerse, int ToVerse)
    {
        public string Reference => FromVerse == ToVerse
            ? $"{Book.Name} {Chapter}:{FromVerse}"
            : $"{Book.Name} {Chapter}:{FromVerse}-{ToVerse}";

        public string Text(bool withNumbers = false)
        {
            var verses = Book.Chapters[Chapter - 1];
            var parts = new List<string>();
            for (var v = FromVerse; v <= ToVerse && v <= verses.Length; v++)
                if (verses[v - 1].Length > 0)
                    parts.Add(withNumbers ? $"{v} {verses[v - 1]}" : verses[v - 1]);
            return string.Join(" ", parts);
        }
    }

    /// <summary>
    /// Bible Louis Segond 1910 (domaine public), lue depuis le même LSG.json que l'application EECC TV.
    /// Recherche par référence (« Jean 3:16-18 », « 1 Co 13 », « Ps 23:1 ») ou par mots.
    /// </summary>
    public sealed class BibleLibrary
    {
        public const string VersionLabel = "LSG";

        /// <summary>Clés du fichier LSG.json → noms français, dans l'ordre canonique.</summary>
        public static readonly (string Key, string Name)[] BookNames =
        [
            ("Genesis", "Genèse"), ("Exodus", "Exode"), ("Leviticus", "Lévitique"), ("Numbers", "Nombres"),
            ("Deuteronomy", "Deutéronome"), ("Joshua", "Josué"), ("Judges", "Juges"), ("Ruth", "Ruth"),
            ("I Samuel", "1 Samuel"), ("II Samuel", "2 Samuel"), ("I Kings", "1 Rois"), ("II Kings", "2 Rois"),
            ("I Chronicles", "1 Chroniques"), ("II Chronicles", "2 Chroniques"), ("Ezra", "Esdras"),
            ("Nehemiah", "Néhémie"), ("Esther", "Esther"), ("Job", "Job"), ("Psalms", "Psaumes"),
            ("Proverbs", "Proverbes"), ("Ecclesiastes", "Ecclésiaste"), ("Song of Solomon", "Cantique des Cantiques"),
            ("Isaiah", "Ésaïe"), ("Jeremiah", "Jérémie"), ("Lamentations", "Lamentations"), ("Ezekiel", "Ézéchiel"),
            ("Daniel", "Daniel"), ("Hosea", "Osée"), ("Joel", "Joël"), ("Amos", "Amos"), ("Obadiah", "Abdias"),
            ("Jonah", "Jonas"), ("Micah", "Michée"), ("Nahum", "Nahum"), ("Habakkuk", "Habacuc"),
            ("Zephaniah", "Sophonie"), ("Haggai", "Aggée"), ("Zechariah", "Zacharie"), ("Malachi", "Malachie"),
            ("Matthew", "Matthieu"), ("Mark", "Marc"), ("Luke", "Luc"), ("John", "Jean"), ("Acts", "Actes"),
            ("Romans", "Romains"), ("I Corinthians", "1 Corinthiens"), ("II Corinthians", "2 Corinthiens"),
            ("Galatians", "Galates"), ("Ephesians", "Éphésiens"), ("Philippians", "Philippiens"),
            ("Colossians", "Colossiens"), ("I Thessalonians", "1 Thessaloniciens"), ("II Thessalonians", "2 Thessaloniciens"),
            ("I Timothy", "1 Timothée"), ("II Timothy", "2 Timothée"), ("Titus", "Tite"), ("Philemon", "Philémon"),
            ("Hebrews", "Hébreux"), ("James", "Jacques"), ("I Peter", "1 Pierre"), ("II Peter", "2 Pierre"),
            ("I John", "1 Jean"), ("II John", "2 Jean"), ("III John", "3 Jean"), ("Jude", "Jude"),
            ("Revelation of John", "Apocalypse"),
        ];

        public IReadOnlyList<BibleBook> Books { get; }

        private BibleLibrary(IReadOnlyList<BibleBook> books) => Books = books;

        public static BibleLibrary Load(string path)
        {
            using var stream = File.OpenRead(path);
            return Load(stream);
        }

        public static BibleLibrary Load(Stream stream)
        {
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement.TryGetProperty("books", out var b) ? b : doc.RootElement;
            var books = new List<BibleBook>();
            for (var index = 0; index < BookNames.Length; index++)
            {
                var (key, name) = BookNames[index];
                if (!root.TryGetProperty(key, out var bookEl) || bookEl.ValueKind != JsonValueKind.Object)
                    continue;
                // Rangé par numéro : le verset 16 est toujours à l'indice 15, même s'il manque des versets.
                var chapters = new List<string[]>();
                foreach (var (number, chapterEl) in ReadNumbered(bookEl))
                {
                    while (chapters.Count < number - 1)
                        chapters.Add([]);
                    var numbered = ReadNumbered(chapterEl).ToList();
                    var verses = new string[numbered.Count == 0 ? 0 : numbered[^1].Number];
                    Array.Fill(verses, "");
                    foreach (var (verse, textEl) in numbered)
                        verses[verse - 1] = textEl.ValueKind == JsonValueKind.String ? textEl.GetString() ?? "" : "";
                    chapters.Add(verses);
                }
                books.Add(new BibleBook(key, name, index >= 39, chapters));
            }
            return new BibleLibrary(books);
        }

        /// <summary>Propriétés « 1 », « 2 »… triées numériquement (l'ordre du fichier n'est pas garanti).</summary>
        private static IEnumerable<(int Number, JsonElement Value)> ReadNumbered(JsonElement element) =>
            element.EnumerateObject()
                .Select(p => (Ok: int.TryParse(p.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n), Number: n, p.Value))
                .Where(x => x.Ok && x.Number > 0 && x.Number < 1000)
                .OrderBy(x => x.Number)
                .Select(x => (x.Number, x.Value));

        /// <summary>Trouve un livre par nom français, abréviation (« 1 Co », « Ps », « Apoc ») ou nom anglais.</summary>
        public BibleBook? FindBook(string text)
        {
            var wanted = Normalize(text);
            if (wanted.Length == 0)
                return null;
            return Books.FirstOrDefault(b => Normalize(b.Name) == wanted || Normalize(b.Key) == wanted)
                ?? Books.FirstOrDefault(b => Normalize(b.Name).StartsWith(wanted, StringComparison.Ordinal))
                ?? Books.FirstOrDefault(b => Normalize(b.Key).StartsWith(wanted, StringComparison.Ordinal));
        }

        /// <summary>
        /// Lit une référence : « Jean 3:16 », « Jean 3.16-18 », « 1 Co 13 », « Psaume 23 ».
        /// Un chapitre seul renvoie le chapitre entier.
        /// </summary>
        public BiblePassage? ParseReference(string? input)
        {
            if (string.IsNullOrWhiteSpace(input))
                return null;
            var text = input.Trim();

            // Sépare le nom du livre (qui peut commencer par 1, 2, 3) des nombres qui suivent.
            var i = text.Length - 1;
            while (i >= 0 && (char.IsDigit(text[i]) || text[i] is ':' or '.' or ',' or '-' or '–' or ' '))
                i--;
            var bookPart = text[..(i + 1)].Trim();
            var numbers = text[(i + 1)..].Trim();
            if (bookPart.Length == 0 && numbers.Length > 0)
                return null;
            // « 1 Jean » sans chapitre : le chiffre fait partie du nom.
            if (numbers.Length > 0 && bookPart.Length == 0)
                return null;

            var book = FindBook(bookPart);
            if (book == null || book.Chapters.Count == 0)
                return null;

            var parts = numbers.Replace('–', '-').Split(new[] { ':', '.', ',' }, 2, StringSplitOptions.TrimEntries);
            if (parts.Length == 0 || parts[0].Length == 0)
                return new BiblePassage(book, 1, 1, book.Chapters[0].Length);
            if (!int.TryParse(parts[0], out var chapter) || chapter < 1 || chapter > book.Chapters.Count)
                return null;
            var verses = book.Chapters[chapter - 1];
            if (verses.Length == 0)
                return null;
            if (parts.Length < 2 || parts[1].Length == 0)
                return new BiblePassage(book, chapter, 1, verses.Length);

            var range = parts[1].Split('-', 2, StringSplitOptions.TrimEntries);
            if (!int.TryParse(range[0], out var from))
                return null;
            var to = from;
            if (range.Length > 1 && int.TryParse(range[1], out var parsedTo))
                to = parsedTo;
            from = Math.Clamp(from, 1, verses.Length);
            to = Math.Clamp(Math.Max(from, to), from, verses.Length);
            return new BiblePassage(book, chapter, from, to);
        }

        /// <summary>Versets contenant tous les mots cherchés (accents et majuscules ignorés).</summary>
        public List<BibleVerseHit> Search(string query, int max = 200)
        {
            var words = Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var hits = new List<BibleVerseHit>();
            if (words.Length == 0)
                return hits;
            foreach (var book in Books)
            {
                for (var c = 0; c < book.Chapters.Count; c++)
                {
                    var verses = book.Chapters[c];
                    for (var v = 0; v < verses.Length; v++)
                    {
                        var normalized = Normalize(verses[v]);
                        if (words.All(w => normalized.Contains(w, StringComparison.Ordinal)))
                        {
                            hits.Add(new BibleVerseHit(book, c + 1, v + 1, verses[v]));
                            if (hits.Count >= max)
                                return hits;
                        }
                    }
                }
            }
            return hits;
        }

        /// <summary>Minuscules, sans accents ni ponctuation, espaces simples.</summary>
        public static string Normalize(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return "";
            var decomposed = text.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            var lastSpace = true;
            foreach (var ch in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                    continue;
                if (char.IsLetterOrDigit(ch))
                {
                    sb.Append(char.ToLowerInvariant(ch));
                    lastSpace = false;
                }
                else if (!lastSpace)
                {
                    sb.Append(' ');
                    lastSpace = true;
                }
            }
            return sb.ToString().Trim();
        }
    }
}
