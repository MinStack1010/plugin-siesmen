using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;
using SynodeExporter.Core;
using SEF = global::SolidEdge.Framework.Interop;

namespace SynodeExporter.AddIn
{
    /// <summary>Wraps the HWND of the Solid Edge main window as the owner of dialogs.</summary>
    internal sealed class Win32Window : IWin32Window
    {
        public Win32Window(IntPtr handle)
        {
            Handle = handle;
        }

        public IntPtr Handle { get; private set; }

        public static IWin32Window FromApplication(SEF.Application app)
        {
            try
            {
                return new Win32Window(new IntPtr(app.hWnd));
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>Outcome of <see cref="ExportGlbCommand.ExportActiveDocument"/>.</summary>
    internal sealed class ExportResult
    {
        public string Path { get; set; }

        /// <summary>Name of the exported Solid Edge document (with its extension), may be null.</summary>
        public string DocumentName { get; set; }

        public int SkippedFaces { get; set; }

        public int SkippedOccurrences { get; set; }

        public bool HasWarnings
        {
            get { return SkippedFaces > 0 || SkippedOccurrences > 0; }
        }

        public string Warning
        {
            get
            {
                return "Warning: " + SkippedFaces + " face(s) and " + SkippedOccurrences
                    + " component(s) could not be exported. See the log:\n" + Logger.LogPath;
            }
        }
    }

    /// <summary>
    /// "Export to GLB" command - equivalent to PluginSynode.ExportGlbCommand (SW):
    /// save file dialog -> read model -> convert coordinates -> write GLB -> notify.
    /// </summary>
    public static class ExportGlbCommand
    {
        public const string Caption = "Synode Exporter";

        public static void Execute(SEF.Application app)
        {
            if (app == null)
            {
                return;
            }
            IWin32Window owner = Win32Window.FromApplication(app);
            try
            {
                string outputPath = AskOutputPath(owner);
                if (string.IsNullOrWhiteSpace(outputPath))
                {
                    return;
                }

                ExportResult result = ExportActiveDocument(app, documentName => outputPath);

                string message = "GLB exported successfully:\n" + result.Path;
                if (result.HasWarnings)
                {
                    message += "\n\n" + result.Warning;
                }
                Show(owner, message, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                Logger.Error("Export to GLB failed", ex);
                Show(owner, ex.Message, MessageBoxIcon.Stop);
            }
        }

        /// <summary>
        /// Export pipeline shared by "Export to GLB" and "Upload to Synode": reads the active document, converts it
        /// to glTF coordinates and writes the GLB to the path returned by <paramref name="resolvePath"/> (called with
        /// the document name, e.g. "Bracket.par", once the model has been read). Must run on the Solid Edge thread.
        /// </summary>
        internal static ExportResult ExportActiveDocument(SEF.Application app, Func<string, string> resolvePath)
        {
            return ExportActiveDocument(app, resolvePath, null, null);
        }

        /// <summary>
        /// Same as <see cref="ExportActiveDocument(SEF.Application, Func{string, string})"/> with the tessellation
        /// quality of the Upload dialog (<paramref name="relativeChordTolerance"/>, null = default) and an optional
        /// status callback (progress dialog).
        /// </summary>
        internal static ExportResult ExportActiveDocument(SEF.Application app, Func<string, string> resolvePath,
            double? relativeChordTolerance, Action<string> status)
        {
            var options = new ExportOptions
            {
                // The Solid Edge API returns meters = the glTF unit (same as UnitScale = 1 in the SW plugin).
                UnitScale = 1f
            };
            if (relativeChordTolerance.HasValue)
            {
                options.RelativeChordTolerance = relativeChordTolerance.Value;
            }
            Action<string> report = text =>
            {
                if (status != null)
                {
                    status(text);
                }
            };

            var watch = Stopwatch.StartNew();
            SetStatus(app, "Synode Exporter: exporting...");
            Cursor previous = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            SolidEdgeGeometryExtractor extractor;
            string outputPath;
            string documentName;
            try
            {
                extractor = new SolidEdgeGeometryExtractor(app, options);
                report("Exporting model to GLB...");
                ExtractedScene solidEdgeScene = extractor.ExtractActiveDocument();
                documentName = solidEdgeScene.Root != null ? solidEdgeScene.Root.Name : null;
                outputPath = resolvePath(documentName);
                ExtractedScene gltfScene = CoordinateConverter.ConvertToGltf(solidEdgeScene, options);
                GlbWriter.WriteGlb(gltfScene, outputPath);
            }
            finally
            {
                Cursor.Current = previous;
                SetStatus(app, string.Empty);
            }

            Logger.Info("GLB exported: " + outputPath + " (" + extractor.TriangleCount + " triangles, "
                + extractor.SkippedFaces + " skipped faces, " + extractor.SkippedOccurrences + " skipped occurrences, "
                + "relative chord tolerance " + options.RelativeChordTolerance + ", "
                + watch.ElapsedMilliseconds + " ms)");
            return new ExportResult
            {
                Path = outputPath,
                DocumentName = documentName,
                SkippedFaces = extractor.SkippedFaces,
                SkippedOccurrences = extractor.SkippedOccurrences
            };
        }

        private static string AskOutputPath(IWin32Window owner)
        {
            using (var dialog = new SaveFileDialog())
            {
                dialog.Title = "Export to GLB";
                dialog.Filter = "GLB files (*.glb)|*.glb";
                dialog.DefaultExt = "glb";
                dialog.AddExtension = true;
                dialog.OverwritePrompt = true;
                dialog.FileName = "solidedge-export.glb";

                DialogResult result = owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
                if (result != DialogResult.OK)
                {
                    return null;
                }
                return dialog.FileName;
            }
        }

        private static void Show(IWin32Window owner, string message, MessageBoxIcon icon)
        {
            if (owner != null)
            {
                MessageBox.Show(owner, message, Caption, MessageBoxButtons.OK, icon);
            }
            else
            {
                MessageBox.Show(message, Caption, MessageBoxButtons.OK, icon);
            }
        }

        private static void SetStatus(SEF.Application app, string text)
        {
            try
            {
                app.StatusBar = text;
            }
            catch
            {
                // The status bar is only used to display progress.
            }
        }
    }
}
