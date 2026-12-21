using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using SF2MusicCooker.Furnace;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace SF2MusicCooker
{
    public sealed class PitchTable
    {
        // Natural
        /*
        private static readonly float[] octave4freqs = new float[]
        {
            264.00f, // C
            275.00f,
            297.00f,
            316.80f,
            330.00f,
            352.00f,
            371.25f,
            396.00f,
            412.50f,
            440.00f, // A
            475.20f,
            495.00f, // B
        };
        */

        // C = 264
        /*
        private static readonly float[] octave4freqs = new float[]
        {
            264.00f, // C
            279.70f,
            296.33f,
            313.95f,
            332.62f,
            352.40f,
            373.35f,
            395.55f,
            419.07f,
            443.99f, // A
            470.39f,
            498.37f, // B
        };
        */

        // A = 440 [Current implementation, +1 octave = double frequency, -1 octave = halve frequency]
        /*
        private static readonly float[] octave4freqs = new float[]
        {
            261.63f, // C
            277.18f,
            293.66f,
            311.13f,
            329.63f,
            349.23f,
            369.99f,
            392.00f,
            415.30f,
            440f,    // A
            466.16f,
            493.88f, // B
        };
        */

        public readonly struct PitchOffsets
        {
            [JsonProperty("ymOffset", Required = Required.Always)]
            public readonly int YMOffset;

            [JsonProperty("ymShift", Required = Required.Always)]
            public readonly int YMShift;

            [JsonProperty("psgOffset", Required = Required.Always)]
            public readonly int PSGOffset;

            [JsonProperty("psgShift", Required = Required.Always)]
            public readonly int PSGShift;

            [JsonConstructor]
            public PitchOffsets(int ymOffset, int ymShift, int psgOffset, int psgShift)
            {
                YMOffset = ymOffset;
                YMShift = ymShift;
                PSGOffset = psgOffset;
                PSGShift = psgShift;
            }
        }

        private readonly struct Entry
        {
            public readonly byte Note;
            public readonly ushort Value;
            public readonly int Frequency;

            public Entry(byte note, ushort value, int frequency)
            {
                Note = note;
                Value = value;
                Frequency = frequency;
            }
        }

        private readonly PitchOffsets _offsets;
        private readonly Entry[] _notes;
        private readonly Entry[] _psgNotes;
        private readonly Dictionary<int, string> _names;

        /// <summary>
        /// Get the indexes of all Cube notes (for either YM or PSG), optionally matching a filter predicate.
        /// </summary>
        public byte[] GetNotes(bool psg, Predicate<byte> filter = null)
        {
            filter = filter ?? (x => true);
            Entry[] source = psg ? _psgNotes : _notes;
            List<byte> notes = new List<byte>(source.Length);
            foreach (Entry entry in source) { if (filter(entry.Note)) notes.Add(entry.Note); }
            return notes.ToArray();
        }

        /// <summary>
        /// Get the indexes of all extra Cube notes that haven't been assigned yet (for either YM or PSG).
        /// </summary>
        public byte[] GetExtraNotes(bool psg)
        {
            Entry[] source = psg ? _psgNotes : _notes;
            List<byte> notes = new List<byte>();
            foreach (Entry entry in source)
            {
                if (entry.Frequency < 0) // Extra notes have negative frequency
                    notes.Add(entry.Note);
            }
            return notes.ToArray();
        }

        /// <summary>
        /// Get Furnace target frequency of a note.
        /// </summary>
        public static int GetFurnaceFrequency(int a4tuning, int note)
        {
            return ShiftFrequency(a4tuning, note);
        }

        /// <summary>
        /// Get shifted frequency of a note shift.
        /// </summary>
        public static int ShiftFrequency(int frequency, int shift, float coeff = 1f)
        {
            return (int)Math.Round(frequency * coeff * Math.Pow(2.0, shift / 12f));
        }

        /// <summary>
        /// Get YM frequency from its raw register value.
        /// </summary>
        public static int GetYMFrequency(int value)
        {
            // https://plutiedev.com/ym2612-registers#reg-A0

            int block = (value & 0b0011100000000000) >> 11;
            int freq = value & 0b0000011111111111;

            return freq << block;
        }

        /// <summary>
        /// Get PSG tone frequency from its raw register value.
        /// </summary>
        public static int GetPSGFrequency(int value)
        {
            // https://www.vgmpf.com/Wiki/images/7/78/SN76489AN_-_Manual.pdf

            return 3570000 / (32 * value); // Using Z80 NTSC clock rate
        }

        /// <summary>
        /// Get the ASM value to output for note/psgNote commands.
        /// </summary>
        public static string GetASMOutput(byte note, TunedMap tuned, TunedMap tunedPsg, bool psg, bool disableNoteMacros)
        {
            if (disableNoteMacros)
            {
                if (psg)
                    return tunedPsg.F2C(note).ToString();
                else
                    return tuned.F2C(note).ToString();
            }
            else
            {
                if (psg)
                    return tunedPsg.F2CName(note);
                else
                    return tuned.F2CName(note);
            }
        }

        /// <summary>
        /// Get the name of a Cube note.
        /// </summary>
        public string GetCubeNoteName(byte cubeNote)
        {
            if (_names.TryGetValue(cubeNote, out string name))
                return name;
            else
                return cubeNote.ToString();
        }

        private TunedMap CreateTunedMap(Entry[] notes, int a4tuning, int shift, int offset)
        {
            byte[] f2c = new byte[NoteBible.LENGTH];
            if (notes.Length > 0)
            {
                Dictionary<int, List<int>> c2f = new Dictionary<int, List<int>>();
                for (int i = 0; i < f2c.Length; i++)
                {
                    int frequency = GetFurnaceFrequency(a4tuning, i + shift);
                    Entry entry = Tools.SelectMin(notes, e => Math.Abs(e.Frequency - frequency));
                    byte cubeNote = (byte)(entry.Note + offset);

                    if (!c2f.TryGetValue(cubeNote, out List<int> furnaceNotes))
                    {
                        furnaceNotes = new List<int>();
                        c2f.Add(cubeNote, furnaceNotes);
                    }

                    furnaceNotes.Add(i);
                    f2c[i] = cubeNote;
                }
                // Identify the supported notes vs. clamped notes
                foreach (var pair in c2f)
                {
                    List<int> furnaceNotes = pair.Value;
                    if (furnaceNotes.Count > 1)
                    {
                        int frequency = notes[pair.Key - offset].Frequency;
                        int mainFurnaceNote = Tools.SelectMin(furnaceNotes, note => Math.Abs(GetFurnaceFrequency(a4tuning, note + shift) - frequency));
                    
                        foreach (int furnaceNote in furnaceNotes)
                        {
                            if (furnaceNote != mainFurnaceNote)
                                f2c[furnaceNote] |= 0x80; // Mark as not supported (thus clamped) with bit 7
                        }
                    }
                }
            }
            return new TunedMap(f2c, GetCubeNoteName);
        }

        /// <summary>
        /// Create a tuned map for the specified A4 tuning value for YM.
        /// </summary>
        public TunedMap CreateTunedMap(int a4tuning)
        {
            return CreateTunedMap(_notes, a4tuning, _offsets.YMShift, _offsets.YMOffset);
        }

        /// <summary>
        /// Create a tuned map for the specified A4 tuning value for PSG tone.
        /// </summary>
        public TunedMap CreatePSGTunedMap(int a4tuning)
        {
            return CreateTunedMap(_psgNotes, a4tuning, _offsets.PSGShift, _offsets.PSGOffset);
        }

        /// <summary>
        /// Write frequencies ASM file.
        /// </summary>
        public void WriteFrequencies(string path)
        {
            string asm = BuildFrequencies("YM_FREQUENCIES", "YM Frequency values for each driver note value from note 0 to $53", _notes);
            File.WriteAllText(Path.Combine(path, "ym_frequencies-standard.asm"), asm);
            Console.WriteLine("> Wrote 'ym_frequencies-standard.asm' file!");
        }

        /// <summary>
        /// Write frequencies ASM file.
        /// </summary>
        public void WritePSGFrequencies(string path)
        {
            string asm = BuildFrequencies("PSG_FREQUENCIES", "PSG Frequency values for each driver note value from note 0 to $3F", _psgNotes);
            File.WriteAllText(Path.Combine(path, "psg_frequencies-standard.asm"), asm);
            Console.WriteLine("> Wrote 'psg_frequencies-standard' file!");
        }

        private string BuildFrequencies(string label, string comment, Entry[] notes)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine();
            sb.Append("; ");
            sb.Append(comment);
            sb.AppendLine(" (this file has been generated by an automated tool)");
            sb.AppendLine();
            sb.Append(label);
            sb.Append(':');
            sb.AppendLine();
            foreach (Entry note in notes)
            {
                sb.Append("    dw ");
                sb.Append(Tools.Hex2ASM(note.Value));
                sb.AppendLine();
            }
            return sb.ToString();
        }

        /// <summary>
        /// Count the Cube notes used by a sheet.
        /// </summary>
        public void CountNotes(string asm, NoteCounter cubeCounter)
        {
            if (asm == null) throw new ArgumentNullException(nameof(asm));
            if (cubeCounter == null) throw new ArgumentNullException(nameof(cubeCounter));

            // TODO: potentially incorrect notes if current note shifting != 0
            // TODO: noise channel exclusion gimmick is not necessary, simply filter values that would be invalid notes (those < 21)

            Dictionary<string, int> reverseMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var pair in _names)
            {
                reverseMap.Add(pair.Value, pair.Key);
            }

            int ToNote(string x)
            {
                if (reverseMap.TryGetValue(x, out int note))
                    return note;
                else
                    return Tools.ConvertASMValue(x);
            }

            byte OffsetAndCast(int note, int offset)
            {
                note -= offset;
                if (note < 0 || note > 0xFF) throw new OverflowException("Found note with invalid value '" + note + "' (must fit within a byte)");
                return (byte)note;
            }

            bool IsNotNoiseChannel(Match match)
            {
                // This is accurate enough for our needs
                string previousLabel = AsmSheetToolkit.GetPreviousLabel(asm, match.Index);
                return previousLabel == null || !previousLabel.EndsWith("Channel_9", StringComparison.OrdinalIgnoreCase);
            }

            Regex regex = new Regex("noteL?[ \t]+([a-zA-Z0-9]+)");
            Regex regexPsg = new Regex("psgNoteL?[ \t]+([a-zA-Z0-9]+)");
            byte[] usedNotes = Tools.GetAllElements(asm, regex, x => OffsetAndCast(ToNote(x), _offsets.YMOffset), IsNotNoiseChannel);
            byte[] usedPsgNotes = Tools.GetAllElements(asm, regexPsg, x => OffsetAndCast(ToNote(x), _offsets.PSGOffset), IsNotNoiseChannel);

            cubeCounter.Add(usedNotes, usedPsgNotes);
        }

        /// <summary>
        /// Count the Furnace and Cube notes used by custom musics.
        /// </summary>
        public void CountNotes(Input[] inputs, NoteCounter cubeCounter, NoteCounter furnaceCounter)
        {
            if (inputs == null) throw new ArgumentNullException(nameof(inputs));
            if (cubeCounter == null) throw new ArgumentNullException(nameof(cubeCounter));
            if (furnaceCounter == null) throw new ArgumentNullException(nameof(furnaceCounter));

            foreach (Input input in inputs)
            {
                FileInfo fur = input.Fur;
                Options options = input.Options;

                using (FileStream stream = fur.OpenRead())
                {
                    Console.WriteLine("Counting notes from '{0}' input file...", fur.Name);

                    FurnaceFile file = FurnaceFile.ProbeUncompressed(stream) ? FurnaceFile.Load(stream) : FurnaceFile.LoadCompressed(stream, null);
                    file = file.DropExtended();
                    file.RemoveUnsupportedNotes();
                    file.Calculate();

                    TunedMap tuned = CreateTunedMap(_notes, file.A4Tuning, _offsets.YMShift, 0);
                    TunedMap tunedPsg = CreateTunedMap(_psgNotes, file.A4Tuning, _offsets.PSGShift, 0);

                    for (int channel = 0; channel <= 8; channel++) // Skip noise generator
                    {
                        if (channel == 5 && file.DAC) continue; // Skip DAC channel

                        byte[] notes = file.ReadNotes(channel);
                        bool psg = channel > 5;
                        NoteBible.Transpose(notes, psg ? options.TransposePSG : options.TransposeFM);

                        TunedMap map = psg ? tunedPsg : tuned;
                        byte[] cubeNotes = map.F2C(notes);
                        cubeCounter.Add(cubeNotes, psg);

                        // Only count Furnace notes if using standard A4 tuning, to avoid bad statistics about actually needed Furnace notes
                        if (file.A4Tuning == FurnaceFile.StandardA4Tuning) furnaceCounter.Add(notes, psg);
                    }
                }
            }
        }

        /// <summary>
        /// Extend notes by recycling unused YM notes, using a priority list of Furnace notes.
        /// </summary>
        public void ExtendNotes(byte[] unusedCubeNotes, byte[] sortedFurnaceNotes)
        {
            ExtendNotes(unusedCubeNotes, sortedFurnaceNotes, _notes);
        }

        /// <summary>
        /// Extend notes by recycling unused PSG notes, using a priority list of Furnace notes.
        /// </summary>
        public void ExtendPSGNotes(byte[] unusedCubeNotes, byte[] sortedFurnaceNotes)
        {
            ExtendNotes(unusedCubeNotes, sortedFurnaceNotes, _psgNotes);
        }

        private void ExtendNotes(byte[] unusedCubeNotes, byte[] sortedFurnaceNotes, Entry[] notes)
        {
            if (unusedCubeNotes == null) throw new ArgumentNullException(nameof(unusedCubeNotes));
            if (sortedFurnaceNotes == null) throw new ArgumentNullException(nameof(unusedCubeNotes));

            bool psg = notes == _psgNotes;
            int shift = psg ? _offsets.PSGShift : _offsets.YMShift;
            TunedMap map = CreateTunedMap(notes, FurnaceFile.StandardA4Tuning, shift, 0);
            RegisterValueLookup lookup = new RegisterValueLookup(psg);
            Func<int, int> freqFn = GetFreqFn(psg);
            string what = psg ? "PSG" : "YM";

            int cursor = 0;

            foreach (byte furnaceNote in sortedFurnaceNotes)
            {
                if (cursor >= unusedCubeNotes.Length) break;

                if (map.IsSupported(furnaceNote)) continue;

                int frequency = GetFurnaceFrequency(FurnaceFile.StandardA4Tuning, furnaceNote - NoteBible.BASE_VALUE + shift);
                ushort value = lookup.Frequency2Value(frequency);
                int actualFrequency = freqFn(value);

                if (Array.Exists(notes, note => note.Value == value)) continue;

                byte cubeNote = unusedCubeNotes[cursor++];

                notes[cubeNote] = new Entry(cubeNote, value, actualFrequency);

                Console.WriteLine("> Recycled {0} driver note {1} to support {2} Furnace note with register value: {3}", what, cubeNote, NoteBible.NameOf(furnaceNote), value);
            }
        }

        private static Func<int, int> GetFreqFn(bool psg)
        {
            if (psg)
                return GetPSGFrequency;
            else
                return GetYMFrequency;
        }

        private static Entry[] ReadFrequencies(string path, bool psg)
        {
            string asm = File.ReadAllText(path);
            int[] values = Tools.GetAllNumericElements(asm, "dw");

            Func<int, int> freqFn = GetFreqFn(psg);
            Entry[] entries = new Entry[values.Length];
            for (int i = 0; i < entries.Length; i++) entries[i] = new Entry((byte)i, (ushort)values[i], freqFn(values[i]));
            return entries;
        }

        private static Entry[] MakeExtra(int offset, int length)
        {
            Entry[] entries = new Entry[length];
            for (int i = 0; i < entries.Length; i++) entries[i] = new Entry((byte)(offset + i), 0x0000, -999999);
            return entries;
        }

        private void HandleExtra(ref Entry[] notes, int slots)
        {
            // We might have room to expand YM/PSG frequencies a little...
            int extraLength = slots - notes.Length;
            if (extraLength >= 0) notes = Tools.Combine(notes, MakeExtra(notes.Length, extraLength));
        }

        public PitchTable(PitchOffsets offsets, string ymFrequenciesPath, string psgFrequenciesPath, string notesNamePath, int ymFrequenciesSlots, int psgFrequenciesSlots)
        {
            _offsets = offsets;
            _notes = ReadFrequencies(ymFrequenciesPath, false);
            _psgNotes = ReadFrequencies(psgFrequenciesPath, true);
            _names = Tools.ReadASMEnumReverseMap(notesNamePath);

            HandleExtra(ref _notes, ymFrequenciesSlots);
            HandleExtra(ref _psgNotes, psgFrequenciesSlots);
        }

        private PitchTable()
        {
            _notes = _psgNotes = new Entry[0];
            _names = new Dictionary<int, string>();
        }

        /// <summary>
        /// Represents an empty pitch table (it can handle empty Furnace files).
        /// </summary>
        public static readonly PitchTable Empty = new PitchTable();
    }
}