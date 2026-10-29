using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MonitorDeck.Core;

namespace MonitorDeck.UI
{
    /// <summary>Settings › Desktop pets: the list of pets, the editor for the chosen one, and sharing pets as .mdpet files.</summary>
    public partial class MainWindow
    {
        public string[] PetKinds => PetConfig.Kinds;
        public string[] PetVoices => PetConfig.Voices;
        public string[] PetMarkings => PetConfig.Markings;

        PetConfig SelectedPet => PetList?.SelectedItem as PetConfig;
        bool _fillingPet;

        static string PetsFolder => Path.Combine(AppPaths.DataDir, "Pets");

        void RefreshPets()
        {
            if (PetList == null) return;
            if (PetList.SelectedItem == null && PetList.Items.Count > 0) PetList.SelectedIndex = 0;
            ShowPet();
        }

        void PetList_Changed(object sender, SelectionChangedEventArgs e) => ShowPet();

        /// <summary>Points the editor at the chosen pet: its skins, which rows apply, and the preview.</summary>
        void ShowPet()
        {
            var p = SelectedPet;
            if (_watchedPet != null && _watchedPet != p) _watchedPet.PropertyChanged -= WatchedPet_Changed;
            if (p != null && _watchedPet != p) p.PropertyChanged += WatchedPet_Changed;
            _watchedPet = p;
            PetEditor.DataContext = p;
            PetEditor.IsEnabled = p != null;
            if (p == null) { PetPreview.Source = null; return; }
            _fillingPet = true;
            var kind = Enum.TryParse<PetKind>(p.Species, out var k) ? k : PetKind.Cat;
            var skins = PetLook.SkinNames(kind);
            // Swapping the list clears the picker's choice (and with it the pet's skin), so put the skin back after.
            var skin = p.Skin;
            PetSkinPicker.ItemsSource = skins;
            p.Skin = kind == PetKind.Picture ? "Custom" : skins.Contains(skin) ? skin : skins[0];
            PetSkinPicker.SelectedItem = kind == PetKind.Picture ? null : p.Skin;
            _fillingPet = false;
            PetSkinRow.Visibility = kind == PetKind.Picture ? Visibility.Collapsed : Visibility.Visible;
            PetCustomColors.Visibility = kind != PetKind.Picture && p.Skin == "Custom" ? Visibility.Visible : Visibility.Collapsed;
            PetPictureRow.Visibility = kind == PetKind.Picture ? Visibility.Visible : Visibility.Collapsed;
            RefreshPetPreview();
        }

        void PetLook_Changed(object sender, RoutedEventArgs e)
        {
            if (_fillingPet) return;
            Dispatcher.BeginInvoke(new Action(ShowPet), System.Windows.Threading.DispatcherPriority.Background);
        }

        PetConfig _watchedPet;
        bool _previewQueued;

        /// <summary>A color or pattern of the chosen pet changed (the color wheel, typing): redraw the preview once things settle.</summary>
        void WatchedPet_Changed(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (_fillingPet || _previewQueued) return;
            if (e.PropertyName is not (nameof(PetConfig.Fur) or nameof(PetConfig.Belly) or nameof(PetConfig.Pattern) or nameof(PetConfig.Pattern2)
                or nameof(PetConfig.Eyes) or nameof(PetConfig.Marking) or nameof(PetConfig.Picture))) return;
            _previewQueued = true;
            Dispatcher.BeginInvoke(new Action(() => { _previewQueued = false; RefreshPetPreview(); }), System.Windows.Threading.DispatcherPriority.Background);
        }

        void RefreshPetPreview()
        {
            var p = SelectedPet;
            if (p == null) return;
            try
            {
                var kind = Enum.TryParse<PetKind>(p.Species, out var k) ? k : PetKind.Cat;
                PetPreview.Source = PetArt.Preview(kind, PetLook.For(kind, p.Skin, p.Fur, p.Belly, p.Pattern, p.Pattern2, p.Marking, p.Eyes), p.Picture);
            }
            catch (Exception ex) { Log.Error(ex, "Pet preview"); }
        }

        static readonly string[] Names = { "Shadow", "Mochi", "Pepper", "Biscuit", "Nugget", "Luna", "Oreo", "Peanut", "Ziggy", "Pumpkin", "Pixel", "Noodle" };

        void PetAdd_Click(object sender, RoutedEventArgs e)
        {
            var pets = _engine.Settings.Pro.Pet.Pets;
            if (pets.Count >= 12) { SetStatus("That's plenty of pets (12 at most)."); return; }
            var species = (sender as FrameworkElement)?.Tag as string ?? "Cat";
            var kind = Enum.TryParse<PetKind>(species, out var k) ? k : PetKind.Cat;
            var pet = new PetConfig { Species = species, Voice = kind == PetKind.Picture ? "None" : species, Skin = kind == PetKind.Picture ? "Custom" : PetLook.SkinNames(kind)[0] };
            pet.Name = Names.FirstOrDefault(n => pets.All(x => x.Name != n)) ?? species;
            if (kind == PetKind.Picture)
            {
                var file = PickFile(this, "Choose a picture for your pet", "Pictures|*.png;*.gif;*.jpg;*.jpeg;*.bmp|All files|*.*");
                if (file == null) return;
                var copy = KeepPicture(file, pet.Id);
                if (copy == null) { SetStatus("That picture couldn't be read."); return; }
                pet.Picture = copy;
                pet.Name = Path.GetFileNameWithoutExtension(file);
                if (pet.Name.Length > 24) pet.Name = pet.Name.Substring(0, 24);
            }
            else
            {
                // A different skin from the pets of the same kind already there, if there's one left.
                var used = pets.Where(x => x.Species == species).Select(x => x.Skin).ToHashSet();
                pet.Skin = PetLook.SkinNames(kind).FirstOrDefault(s => s != "Custom" && !used.Contains(s)) ?? pet.Skin;
            }
            pet.Normalize();
            pets.Add(pet);
            _engine.Settings.Pro.Pet.Enabled = true;
            PetList.SelectedItem = pet;
            PetList.ScrollIntoView(pet);
            SetStatus($"Added {pet.Name}.");
        }

        void PetRemove_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedPet is not PetConfig p) return;
            var pets = _engine.Settings.Pro.Pet.Pets;
            int i = pets.IndexOf(p);
            pets.Remove(p);
            if (pets.Count > 0) PetList.SelectedIndex = Math.Min(i, pets.Count - 1);
            ShowPet();
            SetStatus($"Removed {p.Name}.");
        }

        void PetPicture_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedPet is not PetConfig p) return;
            var file = PickFile(this, "Choose a picture for your pet", "Pictures|*.png;*.gif;*.jpg;*.jpeg;*.bmp|All files|*.*");
            if (file == null) return;
            var copy = KeepPicture(file, p.Id + "-" + DateTime.Now.Ticks);
            if (copy == null) { SetStatus("That picture couldn't be read."); return; }
            p.Picture = copy;
            RefreshPetPreview();
        }

        /// <summary>Checks a picture really is one (and isn't huge), and keeps a copy in MonitorDeck's data folder.</summary>
        static string KeepPicture(string file, string name)
        {
            try
            {
                var info = new FileInfo(file);
                if (!info.Exists || info.Length > 15 * 1024 * 1024) return null;
                using (var s = File.OpenRead(file)) { var d = BitmapDecoder.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad); if (d.Frames.Count == 0) return null; }
                Directory.CreateDirectory(PetsFolder);
                var copy = Path.Combine(PetsFolder, name + info.Extension.ToLowerInvariant());
                File.Copy(file, copy, true);
                return copy;
            }
            catch { return null; }
        }

        // ---------------- sharing pets ----------------

        sealed class PetFile
        {
            public string Format { get; set; } = "MonitorDeck pet";
            public int Version { get; set; } = 1;
            public PetConfig Pet { get; set; }
            /// <summary>A picture pet's image, as PNG/JPEG bytes in base64.</summary>
            public string PictureData { get; set; }
            public string PictureType { get; set; }
        }

        void PetExport_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedPet is not PetConfig p) return;
            var dlg = new Microsoft.Win32.SaveFileDialog { Title = "Save this pet", Filter = "MonitorDeck pet|*.mdpet", FileName = p.Name + ".mdpet" };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                var file = new PetFile { Pet = p };
                if (p.Species == "Picture" && File.Exists(p.Picture))
                {
                    file.PictureData = Convert.ToBase64String(File.ReadAllBytes(p.Picture));
                    file.PictureType = Path.GetExtension(p.Picture).ToLowerInvariant();
                }
                File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true }));
                SetStatus($"Saved {p.Name} to {Path.GetFileName(dlg.FileName)}. Share the file and others can import it.");
            }
            catch (Exception ex) { SetStatus("Couldn't save the pet: " + ex.Message); }
        }

        void PetImport_Click(object sender, RoutedEventArgs e)
        {
            var path = PickFile(this, "Add a pet", "MonitorDeck pet|*.mdpet|All files|*.*");
            if (path == null) return;
            try
            {
                if (new FileInfo(path).Length > 25 * 1024 * 1024) { SetStatus("That file is too big to be a pet."); return; }
                var file = JsonSerializer.Deserialize<PetFile>(File.ReadAllText(path));
                if (file?.Format != "MonitorDeck pet" || file.Pet == null) { SetStatus("That isn't a MonitorDeck pet file."); return; }
                var p = file.Pet;
                p.Id = Guid.NewGuid().ToString("N");
                p.Picture = "";
                if (p.Species == "Picture")
                {
                    // The image comes inside the file: check it's really a picture before keeping it.
                    var ext = file.PictureType is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" ? file.PictureType : ".png";
                    if (string.IsNullOrEmpty(file.PictureData)) { SetStatus("That picture pet has no picture in it."); return; }
                    var bytes = Convert.FromBase64String(file.PictureData);
                    using (var ms = new MemoryStream(bytes)) { var d = BitmapDecoder.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad); if (d.Frames.Count == 0) throw new InvalidDataException(); }
                    Directory.CreateDirectory(PetsFolder);
                    p.Picture = Path.Combine(PetsFolder, p.Id + ext);
                    File.WriteAllBytes(p.Picture, bytes);
                }
                p.Normalize();
                var pets = _engine.Settings.Pro.Pet.Pets;
                if (pets.Count >= 12) { SetStatus("That's plenty of pets (12 at most)."); return; }
                pets.Add(p);
                _engine.Settings.Pro.Pet.Enabled = true;
                PetList.SelectedItem = p;
                SetStatus($"Added {p.Name}.");
            }
            catch (Exception ex) { SetStatus("Couldn't read that pet file: " + ex.Message); }
        }
    }
}
