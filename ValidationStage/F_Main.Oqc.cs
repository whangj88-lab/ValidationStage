using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ValidationStage.Devices;

namespace ValidationStage
{
    // OQC 측정 (사내 전용). 업체 배포본에는 넣지 않는다: Package\Build-Package.ps1 이 이름에 Oqc 가 들어간 파일을 빼고, 남은 샘플에
    // 관련 코드가 있으면 멈춘다. 그래서 다른 파일(F_Main.cs, 디자이너)에는 관련 코드를 두지 않고 버튼도 여기서 만든다.
    public partial class F_Main
    {
        private static readonly Axis[] OqcAxes = { Axis.X, Axis.Y, Axis.Z, Axis.TX, Axis.TY, Axis.TZ };
        private readonly ComboBox _oqcAxisCombo = new ComboBox();

        protected override void OnShown(EventArgs e)
        {
            _oqcAxisCombo.Name = "_oqcAxisCombo";
            _oqcAxisCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            _oqcAxisCombo.Size = new Size(90, 23);
            _oqcAxisCombo.Margin = new Padding(20, 6, 3, 3);
            _oqcAxisCombo.Items.Add("6축 전체");
            _oqcAxisCombo.Items.AddRange(OqcAxes.Select(a => (object)a.ToString()).ToArray());
            _oqcAxisCombo.SelectedIndex = 0;
            var button = new Button
            {
                Name = "_oqcButton",
                Size = new Size(90, 23),
                Margin = new Padding(3, 6, 3, 3),
                Text = "OQC 측정",
                UseVisualStyleBackColor = true
            };
            button.Click += OqcButton_Click;
            foreach (Control control in new Control[] { _oqcAxisCombo, button, CreateOqcProbeRecordButton() })
            {
                _measurePanel.Controls.Add(control);
                _measurePanel.Controls.SetChildIndex(control, _measurePanel.Controls.GetChildIndex(_measureInfoLabel));
            }
            base.OnShown(e);
        }

        private async void OqcButton_Click(object sender, EventArgs e)
        {
            int selected = _oqcAxisCombo.SelectedIndex;
            Axis[] axes = selected == 0 ? OqcAxes : new[] { OqcAxes[selected - 1] };
            if (!RequireMeasureReady())
            {
                return;
            }
            DialogResult answer = MessageBox.Show(
                $"OQC 측정: {string.Join(", ", axes)}\n\n" +
                (axes.Any(a => a >= Axis.TX) ? "시작할 때 TX, TY, TZ 피벗과 Fid Org 를 새로 찾아 저장합니다 (저장된 값을 바꿉니다).\n" : "") +
                "축마다 CSH 원점을 다시 찾은 뒤(프로브 영점 포함), 위치마다 프로브 10회와 비전 10프레임을 잽니다.\n" +
                "X, Y ±1700 µm / Z ±1400 µm (10 µm 간격), TX, TY, TZ ±180 arcmin (1 arcmin 간격)\n\n" +
                "실제로는 백래시 제거 때문에 시작 쪽으로 X, Y, Z 는 300 µm, TX, TY, TZ 는 15 arcmin 더 움직입니다 (예: X -2000 µm).\n" +
                $"6축 전체는 한 시간 넘게 걸릴 수 있습니다.\n\n결과: {ValidationSystem.OqcDirectory}\n" +
                "속도는 중속으로 바뀌고, 끝나면 저속으로 돌아옵니다.\n\n" +
                "이 범위에서 스테이지 리밋과 프로브 스트로크에 여유가 있고, 주변에 부딪힐 것이 없는지 확인하셨습니까?",
                "OQC 측정", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.OK)
            {
                return;
            }
            await RunMeasureAsync($"OQC 측정 ({_oqcAxisCombo.Text})", () => _system.RunOqcAsync(axes));
        }
    }
}
