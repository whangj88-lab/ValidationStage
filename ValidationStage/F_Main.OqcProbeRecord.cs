using System;
using System.Drawing;
using System.Windows.Forms;
using ValidationStage.Devices;

namespace ValidationStage
{
    // 정지 상태 프로브 기록 버튼 (사내 시험용). 이름에 Oqc 가 들어가 업체 배포본에서 빠진다 (F_Main.Oqc.cs 설명 참고).
    public partial class F_Main
    {
        private Button CreateOqcProbeRecordButton()
        {
            var button = new Button
            {
                Name = "_oqcProbeRecordButton",
                Size = new Size(110, 23),
                Margin = new Padding(3, 2, 3, 3),
                Text = "정지 프로브 기록",
                UseVisualStyleBackColor = true
            };
            button.Click += OqcProbeRecordButton_Click;
            return button;
        }

        private async void OqcProbeRecordButton_Click(object sender, EventArgs e)
        {
            if (!RequireProbeConnected())
            {
                return;
            }
            DialogResult answer = MessageBox.Show(
                "아무 축도 움직이지 않고 프로브 7개를 3분 동안 계속 읽어 떨림을 기록합니다.\n\n" +
                "시작하기 전에 모든 축이 멈춰 있는지 확인하고, 기록하는 동안 장비를 건드리지 마세요.\n" +
                $"[전체 정지]를 누르면 그때까지 읽은 값만 저장합니다.\n\n결과: {ValidationSystem.OqcDirectory}",
                "정지 프로브 기록", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
            if (answer != DialogResult.OK)
            {
                return;
            }
            await RunMeasureAsync("정지 프로브 기록", () => _system.RecordProbesAtRestAsync());
        }
    }
}
