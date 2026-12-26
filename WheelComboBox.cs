using System;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace WindowsCleaner
{
    /// <summary>
    /// Auswahlfeld, das sich im zugeklappten Zustand mit dem Mausrad durchblättern
    /// lässt – immer genau ein Eintrag pro Raststufe, egal ob das Feld den Fokus
    /// hat. Mausrad runter = nächster Eintrag. Ist die Liste aufgeklappt, scrollt
    /// sie wie gewohnt.
    /// </summary>
    public sealed class WheelComboBox : ComboBox
    {
        // Aussehen kommt aus dem Stil in App.xaml (basiert auf DefaultComboBoxStyle),
        // damit es exakt wie die anderen Windows-11-Auswahlfelder aussieht.
        public WheelComboBox()
        {
            DefaultStyleKey = typeof(ComboBox);
        }

        protected override void OnPointerWheelChanged(PointerRoutedEventArgs e)
        {
            if (IsDropDownOpen || Items.Count == 0)
            {
                base.OnPointerWheelChanged(e);
                return;
            }

            int delta = e.GetCurrentPoint(this).Properties.MouseWheelDelta;
            if (delta != 0)
            {
                int step = delta < 0 ? 1 : -1;
                int index = SelectedIndex + step;
                // Trennlinien (deaktivierte Einträge) überspringen.
                while (index >= 0 && index < Items.Count && Items[index] is ComboBoxItem { IsEnabled: false })
                    index += step;
                if (index >= 0 && index < Items.Count && index != SelectedIndex)
                    SelectedIndex = index;
            }
            // Nicht an das Standardverhalten weitergeben (sonst doppelte Schritte
            // bzw. Scrollen der ganzen Seite).
            e.Handled = true;
        }
    }
}
