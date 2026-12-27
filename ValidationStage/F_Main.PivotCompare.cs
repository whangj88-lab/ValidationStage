using System;
using System.Drawing;
using System.Windows.Forms;
using ValidationStage.Devices;

namespace ValidationStage
{
    // [임시] 프리즘 피벗 계산 방식(원 맞춤 / 각도 사용) 비교 측정 버튼. 방식을 정한 뒤 삭제한다
    // (삭제할 것은 DLL 의 ValidationSystem.PivotCompare.cs 맨 위에 적어 두었다).
    public partial class F_Main
    {
        private void InitPivotCompare()
        {
            var button = new Button
            {
                Name = "_pivotCompareButton",
                Size = new Size(110, 25),
                Text = "피벗 방식 비교",
                UseVisualStyleBackColor = true
            };
            button.Click += PivotCompareButton_Click;
            _measurePanel.Controls.Add(button);
            _measurePanel.Controls.SetChildIndex(button, _measurePanel.Controls.GetChildIndex(_measureInfoLabel));
            _measurePanel.Height += 24;   // 버튼 때문에 다음 줄로 밀린 [저장된 피벗] 표시가 보이게
        }

        private async void PivotCompareButton_Click(object sender, EventArgs e)
        {
            PivotTarget target = PivotTargets[_pivotCombo.SelectedIndex];
            if (target != PivotTarget.P45 && target != PivotTarget.PTX && target != PivotTarget.All)
            {
                MessageBox.Show("왼쪽 Pivot 콤보에서 P45, PTX, 전체 중 하나를 고른 뒤 다시 누르세요.\n(전체 = P45 와 PTX 둘 다)",
                    "피벗 방식 비교", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!RequireMeasureReady())
            {
                return;
            }
            string axes = target == PivotTarget.All ? "P45, PTX" : target.ToString();
            DialogResult answer = MessageBox.Show(
                $"{axes} 피벗을 원 맞춤과 각도 사용으로 번갈아 찾아 비교합니다. (축마다 15 ~ 30분 예상)\n\n" +
                "시험 1: 방식마다 5회씩 피벗을 찾고, 찾은 피벗으로 ±3° 돌려 마크가 실제로 움직인 거리를 잽니다.\n" +
                "시험 2: 피벗을 0 ~ 300 µm 일부러 어긋나게 넣고, 두 방식이 그 값을 맞히는지 봅니다.\n\n" +
                $"저장된 피벗은 바뀌지 않습니다. 결과: {ValidationSystem.PivotCompareDirectory}\n" +
                "속도는 중속으로 바뀌고, 끝나면 저속으로 돌아옵니다.\n\n" +
                "이 범위에서 프로브와 주변에 부딪힐 것이 없는지 확인하셨습니까?",
                "피벗 방식 비교", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.OK)
            {
                return;
            }
            await RunMeasureAsync($"피벗 방식 비교 ({axes})", () => _system.ComparePrismPivotMethodsAsync(target));
        }
    }
}
