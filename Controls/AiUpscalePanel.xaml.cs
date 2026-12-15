using System.Collections;
using System.Windows.Controls;

namespace VTMediaConvert.Controls;

public partial class AiUpscalePanel : UserControl
{
    public AiUpscalePanel() => InitializeComponent();

    public IList Selection => AiQueue.SelectedItems;
}
