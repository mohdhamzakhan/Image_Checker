using Image_Checker.Services;

namespace Image_Checker.WinForm
{
    // Support for monitored sources whose images arrive in ONE folder (profile.FlatFolder):
    // there is no OK / NG sub-folder, so the system's answer is all there is.
    public partial class Form1
    {
        /// <summary>NG answers found in one-folder sources during this monitoring session.</summary>
        private int _ngDetectedCount;

        /// <summary>
        /// Red alert for an NG answer in a one-folder source. Unlike a critical miss, nothing was "passed as OK":
        /// the product was simply found defective and should be taken out.
        /// </summary>
        private async void FlashNgDetected(string imagePath, string fileName, float confidence, string source)
        {
            if (File.Exists(imagePath))
            {
                var old = pictureBox.Image;
                try { pictureBox.Image = ExplainImaging.LoadCopy(imagePath); }
                catch { pictureBox.Image = null; }
                old?.Dispose();
            }

            lblStatus.Text = $"🔴 NG DETECTED #{_ngDetectedCount}  [{source}]\n" +
                             $"   File: {fileName}  |  Confidence: {confidence:P2}\n" +
                             $"   USB alert light is ON - check the product, then click 'Clear Alerts'.";
            lblStatus.ForeColor = Color.White;

            for (int i = 0; i < 6; i++)
            {
                lblStatus.BackColor = i % 2 == 0 ? Color.FromArgb(211, 47, 47) : Color.FromArgb(183, 28, 28);
                await Task.Delay(250);
            }
            lblStatus.BackColor = Color.FromArgb(211, 47, 47);
        }
    }
}
