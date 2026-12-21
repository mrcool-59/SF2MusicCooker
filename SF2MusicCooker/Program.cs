using SF2MusicCooker.Furnace;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace SF2MusicCooker
{
    static class Program
    {
        static void Main(string[] args)
        {
            Arguments arguments = new Arguments(args);
            string postBuild = null; // Argument to pass to postbuild script, if it needs to run
            Stopwatch stopwatch = Stopwatch.StartNew();

            try
            {
                arguments.ThrowIfInvalid();
                string rootFolder = Path.GetFullPath(arguments.Path);
                Console.WriteLine("Path to repository: {0}", rootFolder);
                if (!Directory.Exists(rootFolder)) throw new DirectoryNotFoundException("Folder \"" + rootFolder + "\" doesn't exist!");

                Layout[] layouts = Layout.Load(rootFolder, "layouts.json");
                Layout layout = Layout.Select(layouts) ?? throw new NotSupportedException("No layout matches the provided repository! (see layouts.json)");

                Output output = layout.Build();
                Console.WriteLine("Loading vanilla music data (numbers, names, sheets, FM instruments, PCM samples)...");
                output.LoadVanilla();

                List<Input> inputs = new List<Input>();
                List<Sheet> sheets = new List<Sheet>();
                string folder = arguments.InputFolder ?? "Input";
                FileInfo[] musics = arguments.Vanilla ? Array.Empty<FileInfo>() : Tools.GetActiveFiles(folder, "*music*.fur");
                FileInfo[] sfxs = arguments.Vanilla ? Array.Empty<FileInfo>() : Tools.GetActiveFiles(folder, "*sfx*.fur");
                Dictionary<int, Options> overrides = Options.ReadOverrideOptions(folder);

                // Process each supplied file
                DoMusics(inputs, sheets, musics, output, arguments, overrides);
                DoSFXs(inputs, sheets, sfxs, output, arguments, overrides);

                // Warning if no input was provided (unless we do vanilla output)
                if (arguments.Vanilla) Console.WriteLine("Reproducing vanilla music data...");
                else if (inputs.Count == 0) Console.WriteLine("WARNING: No recognized input .fur file found! The tool can still proceed anyway...");

                // Nuke vanilla
                output.NukeVanilla(arguments.NukeMusic, arguments.NukeSFX);

                // Pad the music banks
                output.PadLast();

                // Remove unused assets
                output.RemoveUnusedAssets(true);

                // Plan extended notes
                output.PlanExtendedNotes(inputs.ToArray(), !arguments.DisableExtendedNotes, !arguments.RecycleUnusedNotes, true);

                // Build sheets that have been deferred
                int done = 0;
                try
                {
                    foreach (Sheet sheet in sheets)
                    {
                        sheet.Build();
                        done++;
                    }
                }
                catch (Exception)
                {
                    Console.WriteLine("/!\\ A serious error occured while building a sheet that prevents the tool from proceeding further.");
                    if (done < inputs.Count - 1)
                    {
                        Console.WriteLine("/!\\ The following inputs would have followed if no occur had occured:");
                        for (int i = done + 1; i < inputs.Count; i++) Console.WriteLine("    {0}", inputs[i].Fur.Name);
                    }
                    PrintSlots(output);
                    throw;
                }

                // Verify SFXs are in a valid state (should always be successful)
                output.VerifyAndUpdateSFXDependencies();

                // Show time amount used to build musics
                Console.WriteLine("-- TOTAL BUILD TIME: {0} sec --", stopwatch.Elapsed.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture));

                // Show important info
                PrintSlots(output);

                // Show bank summary and ask if we should write to DISASM folder
                bool writeToDISASM = VerifyBanksAndPrompt(arguments, output);
                if (writeToDISASM)
                {
                    Console.WriteLine("Writing to {0}...", output.Name);
                    output.WriteToDISASM();
                    postBuild = "\"" + rootFolder + "\"";
                }
                else
                {
                    Console.WriteLine("Writing output files...");
                    output.WriteToFolder("Output");
                    postBuild = null;
                }
                Console.WriteLine("SUCCESS");
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERROR: {0}", Tools.Unwrap(ex));
                Environment.ExitCode = 1;
            }

            if (!arguments.NoPause)
            {
                Console.WriteLine("-- Press a key to exit --");
                _ = Console.ReadKey(true);
            }

            string path = Path.GetFullPath("POSTBUILD.bat");
            if (postBuild != null && !arguments.NoPostBuild && File.Exists(path))
            {
                Process.Start(new ProcessStartInfo()
                {
                    UseShellExecute = true,
                    FileName = path,
                    WorkingDirectory = Path.GetDirectoryName(path),
                    Arguments = postBuild
                });
            }
        }

        static void PrintSlots(Output output)
        {
            // Show number of FM instruments in use
            Console.WriteLine("> FM instruments used: {0}/{1}", output.Instruments.UsedSlots, output.Instruments.Slots);

            // Show number of PCM slots in use
            Console.WriteLine("> Sample slots used: {0}/{1}", output.Samples.UsedSlots, output.Samples.Slots);
        }

        static bool VerifyBanksAndPrompt(Arguments arguments, Output output)
        {
            Console.WriteLine("Bank storage summary:");
            bool overloaded = output.PrintSize();
            bool autoYes = arguments.AutoYes;
            bool autoNo = arguments.AutoNo;
            if (overloaded)
            {
                if (autoYes || autoNo)
                {
                    autoYes = false;
                    autoNo = false;
                    Console.WriteLine("! Auto Y/N has been turned off because one of the Banks is overloaded and requires manual review.");
                }
                Console.WriteLine("WARNING: At least 1 Bank is overloaded, assembling the ROM will either fail or produce broken results!");
                Console.WriteLine("         For musics: you should move some musics from that Music Bank to Music Banks that still have remaining space.");
                if (output.Name == "SF2DISASM" && !output.HasExtBanks)
                {
                    Console.WriteLine("         /!\\ We highly recommand you enable 'EXPANDED_MUSIC_BANKS' feature in 'sf2patches.asm' to solve this issue. /!\\");
                }
                Console.WriteLine("         For SFXs: sorry, you have no other option but to sacrifice some of your SFXs to make room.");
            }

            bool writeToDISASM = autoYes && !autoNo;
            if (!autoYes && !autoNo)
            {
                Console.WriteLine("The tool is about to write output files (Y/N).");
                Console.WriteLine("* Press 'Y' to write output files directly to the appropriate locations in {0} folder.", output.Name);
                Console.WriteLine("* Press 'N' to write to 'Output' folder instead (any existing 'Output' folder will be deleted beforehand).");
                WaitForYesNo(ref writeToDISASM);

                if (overloaded && writeToDISASM)
                {
                    Console.WriteLine("Are you really sure? The ROM *will* be broken! (Y/N)");
                    WaitForYesNo(ref writeToDISASM);
                }
            }
            return writeToDISASM;
        }

        static void WaitForYesNo(ref bool answer)
        {
            while (true)
            {
                ConsoleKeyInfo info = Console.ReadKey(true);
                answer = info.Key == ConsoleKey.Y;
                if (info.Key == ConsoleKey.Y || info.Key == ConsoleKey.N) break;
            }
        }

        static void DoMusics(List<Input> inputs, List<Sheet> sheets, FileInfo[] furs, Output output, Arguments arguments, Dictionary<int, Options> overrides)
        {
            if (furs.Length == 0) return;

            HashSet<int> provided = new HashSet<int>();

            foreach (FileInfo fur in furs)
            {
                Tools.ExtractNumberAndName(fur.Name, true, out int number, out _, out _, out _);

                if (!provided.Add(number)) throw new InvalidOperationException("Cannot provide multiple .fur files for music " + number);
            }

            foreach (FileInfo fur in furs)
            {
                Tools.ExtractNumberAndName(fur.Name, true, out int number, out int moveFrom, out bool isSwap, out string name);

                if (arguments.Only >= 0 && number != arguments.Only) continue;

                // Some musics come in pairs in vanilla SF2, we need to carefully handle those to not break the reassembly when replacing these musics
                int pairNumber = output.GetPairedMusic(number);
                if (provided.Contains(pairNumber)) pairNumber = 0; // Both elements of the pair have been provided, no need to use this hack

                // Prepare the options
                Options options = Options.GetFinalOptions(number, true, arguments.Options, overrides);

                // If only processing one music, set number to 33 so it can play immediately in test menu
                if (arguments.Only >= 0) number = moveFrom = 33;

                // Build the input
                Input input = new Input(fur, number, pairNumber, options, name);
                inputs.Add(input);

                // Generate the builder
                Func<string> builder = Builder(input, output);

                // Build ASM name
                string asmName = "MUSIC_CUSTOM_" + Tools.GetASMValidName(name);

                // Create a deferred sheet
                Sheet sheet = Sheet.Later(builder);
                sheets.Add(sheet);

                // Send to output!
                Song song = new Song(number, name, asmName, sheet);
                if (moveFrom != 0)
                {
                    if (moveFrom == number)
                    {
                        // Replace
                        output.Replace(song, arguments.IncludeOriginalNames);
                        if (pairNumber > 0)
                        {
                            output.Replace(new Song(pairNumber, name, asmName, Sheet.Clone), arguments.IncludeOriginalNames);
                            Console.WriteLine("WARNING: music {0} will also be replaced by music {1} since they are linked in pairs", pairNumber, number);
                        }
                    }
                    else
                    {
                        // Move-replace or move-swap
                        if (pairNumber > 0)
                        {
                            throw new NotSupportedException("Sorry, MOVE-REPLACE and MOVE-SWAP cannot be used on music " + number + " because it is paired with music " + pairNumber + Environment.NewLine
                                + "Please use REPLACE instead for these musics (keep in mind you can MOVE-REPLACE or MOVE-SWAP other musics to make room in a specific overloaded Music Bank)");
                        }
                        else
                        {
                            output.MoveReplace(song, moveFrom, isSwap, arguments.IncludeOriginalNames);
                        }
                    }
                }
                else
                {
                    // Add
                    output.Add(song);
                }
            }
        }

        static void DoSFXs(List<Input> inputs, List<Sheet> sheets, FileInfo[] furs, Output output, Arguments arguments, Dictionary<int, Options> overrides)
        {
            if (furs.Length == 0) return;

            List<SFX> sfxs = new List<SFX>(furs.Length);

            foreach (FileInfo fur in furs)
            {
                Tools.ExtractNumberAndName(fur.Name, false, out int number, out int moveFrom, out _, out string name);

                if (arguments.Only >= 0 && number != arguments.Only) continue;

                // Pick a pointer name
                string pointerName = "CSFX_" + sfxs.Count;

                // Prepare the options
                Options options = Options.GetFinalOptions(number, false, arguments.Options, overrides);

                // Build the input
                Input input = new Input(fur, number, pointerName, options, name);
                inputs.Add(input);

                // Generate the builder
                Func<string> builder = Builder(input, output);

                // Build ASM name
                string asmName = "SFX_CUSTOM_" + Tools.GetASMValidName(name);

                // Create a deferred sheet
                Sheet sheet = Sheet.Later(builder);
                sheets.Add(sheet);

                // Done!
                sfxs.Add(new SFX(number, name, asmName, pointerName, sheet));
            }

            // Send to output!
            output.AddOrReplaceSFX(sfxs.ToArray(), arguments.IncludeOriginalNames);
        }

        static Func<string> Builder(Input input, Output output)
        {
            return () =>
            {
                FileInfo fur = input.Fur;
                Options options = input.Options;
                FMInstruments instruments = output.Instruments;
                PCMInstruments samples = output.Samples;
                PSGInstruments envelopes = output.Envelopes;
                PitchTable pitch = output.Pitch;

                using (FileStream stream = fur.OpenRead())
                {
                    Console.WriteLine("Reading '{0}' input file...", fur.Name);

                    // We first need to understand the contents of the .fur file
                    FurnaceFile file = FurnaceFile.ProbeUncompressed(stream) ? FurnaceFile.Load(stream) : FurnaceFile.LoadCompressed(stream, options.DumpUncompressed ? Path.Combine("Uncompressed", fur.Name) : null);

                    // We can't work with extended channel 3, but we can cut the channels back to standard 10
                    FurnaceFile newFile = file.DropExtended();
                    if (newFile != file)
                    {
                        file = newFile;
                        Console.WriteLine("! YM is in Extended Channel 3 mode, it is unsupported and the extra channels will be ignored");
                        Console.WriteLine("! You should edit your file to get rid of Extended Channel 3 and make a regular Channel 3 version instead");
                    }

                    // Remove notes we don't support in the note bible
                    int removed = file.RemoveUnsupportedNotes();
                    if (removed > 0) Console.WriteLine("! Removed {0} unsupported notes (notes must be between {1} and {2})", removed, NoteBible.FirstSupportedNote.Name, NoteBible.LastSupportedNote.Name);

                    // Remove various elements if the appropriate option is enabled
                    if (options.RemoveRelease)
                    {
                        removed = file.RemoveNote(PatternCell.NoteRelease);
                        if (removed > 0) Console.WriteLine("> Removed {0} note release commands (===)", removed);
                    }
                    if (options.RemoveOff)
                    {
                        removed = file.RemoveNote(PatternCell.NoteOff);
                        if (removed > 0) Console.WriteLine("> Removed {0} note off commands (OFF)", removed);
                    }
                    if (options.RemoveVol)
                    {
                        removed = file.RemoveVolume();
                        if (removed > 0) Console.WriteLine("> Removed {0} volume commands", removed);
                    }
                    if (options.RemovePan)
                    {
                        removed = file.RemoveEffect(Effect.Pan) + file.RemoveEffect(Effect.PanTrinary);
                        if (removed > 0) Console.WriteLine("> Removed {0} panning commands", removed);
                    }
                    if (options.RemoveLegato)
                    {
                        removed = file.RemoveEffect(Effect.Legato);
                        if (removed > 0) Console.WriteLine("> Removed {0} legato commands", removed);
                    }

                    // Apply rewrite logic
                    Rewriter.Execute(file, options.EnableRewrite);

                    // Sample rate and volume coeffs for samples
                    Volume volume = options.ToVolume(file.MasterVolume);
                    file.ScaleSamples(options.SampleRateCoeff, volume.Sample);

                    // Mute samples switch
                    int numSamples = file.Samples.Length;
                    if (options.MuteSamples && numSamples > 0)
                    {
                        file.MuteSamples();
                        Console.WriteLine("> Muted {0} samples (--mutesamples) and disabled DAC channel", numSamples);
                    }
                    
                    // Adjust the playback rate to play nice with YM timer and SFXs play speed
                    AsmSheetWriter.AdjustPlayRate(ref file, input.PointerName != null, !options.PreserveRate, options.DivideRows);

                    // We are done with first pass of edits
                    file.Calculate();

                    // Make sure note OFF commands are avoided on FM channels and note releases with zero volume should be changed to note OFF
                    int changed = file.NormalizeNoteOff();
                    if (changed > 0) Console.WriteLine("> Normalized {0} note release/OFF commands", changed);

                    // One very last thing: remove notes on DAC channel that don't actually play a sample! (or even disable DAC if requested)
                    removed = file.RemoveInvalidDACNotes(options.MuteSamples);
                    if (removed > 0 && !options.MuteSamples) Console.WriteLine("! Removed {0} invalid notes on DAC channel (notes that don't actually play a sample)", removed);

                    // We might need to recalculate (second pass)
                    if (changed > 0 || removed > 0) file.Calculate(); 

                    // Sample support check
                    if (file.DAC && !output.SupportSamples) throw new NotSupportedException("This " + output.Name + " repository is not set up to support custom samples (is it missing a feature branch merge?)");

                    // Identify the instruments that are really used and verify their usage is valid
                    Instrument[] usedInstruments = file.GetUsedInstruments(true, true, true);
                    int unused = file.Instruments.Length - usedInstruments.Length;
                    if (unused > 0) Console.WriteLine("> This file has {0} unused instruments", unused);

                    // Warn the user of unsupported effects the .fur file may have
                    AsmSheetWriter.PrintUnsupportedEffects(file);

                    // Print loop info of this .fur file
                    AsmSheetWriter.PrintLoop(file);

                    // Print first note ticks of this .fur file
                    if (options.DumpNotes) AsmSheetWriter.PrintFirstNote(file);

                    // Complete the global FM instruments by those present in this .fur file, if they are really used
                    instruments.AddMany(usedInstruments, options.DumpNotes);

                    // Complete the global samples by those present in this .fur file, if they are really used
                    samples.AddMany(file, options.DumpNotes);

                    // Prepare the Furnace to Cube instrument map
                    InstrumentMap map = new InstrumentMap(instruments, samples, file, usedInstruments);

                    // Prepare the title
                    string title = "[CUSTOM] " + input.Name;

                    // Write the ASM sheet of the music/SFX
                    if (input.SFX)
                        return AsmSheetWriter.WriteSFX(file, options, map, envelopes, pitch, input.PointerName, SFXType.Automatic, title);
                    else
                        return AsmSheetWriter.Write(file, options, map, envelopes, pitch, input.Number, input.PairNumber, title);
                }
            };
        }
    }
}