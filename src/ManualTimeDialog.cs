using System;
using System.Drawing;
using System.Windows.Forms;

namespace GPTResetWidget
{
    /// <summary>
    /// Tibo의 X 공지 문구가 자동 파싱되지 않을 때
    /// 사용자가 직접 예정 리셋 시각(로컬 KST 기준)을 입력하는 초소형 대화상자입니다.
    /// </summary>
    public sealed class ManualTimeDialog : Form
    {
        private readonly DateTimePicker _picker;
        public DateTime? SelectedUtc { get; private set; }
        public bool Cleared { get; private set; }

        public ManualTimeDialog(DateTime? currentUtc)
        {
            Text = "예정 리셋 시각 설정";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            ClientSize = new Size(300, 128);
            BackColor = Color.FromArgb(24, 27, 36);
            ForeColor = Color.FromArgb(236, 240, 248);

            var label = new Label
            {
                Text = "예정된 리셋 시각 (로컬 시간):",
                Left = 16,
                Top = 16,
                Width = 268,
                Height = 20,
                ForeColor = Color.FromArgb(200, 208, 224)
            };

            DateTime initialLocal = currentUtc.HasValue && currentUtc.Value > DateTime.UtcNow
                ? currentUtc.Value.ToLocalTime()
                : DateTime.Now.AddHours(3);

            _picker = new DateTimePicker
            {
                Format = DateTimePickerFormat.Custom,
                CustomFormat = "yyyy-MM-dd  HH:mm",
                Left = 16,
                Top = 42,
                Width = 268,
                Value = initialLocal
            };

            var btnSave = new Button
            {
                Text = "적용",
                Left = 124,
                Top = 82,
                Width = 76,
                Height = 28,
                DialogResult = DialogResult.OK,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(56, 189, 148),
                ForeColor = Color.FromArgb(14, 18, 26)
            };
            btnSave.FlatAppearance.BorderSize = 0;
            btnSave.Click += delegate
            {
                SelectedUtc = _picker.Value.ToUniversalTime();
                Cleared = false;
            };

            var btnClear = new Button
            {
                Text = "초기화",
                Left = 16,
                Top = 82,
                Width = 72,
                Height = 28,
                DialogResult = DialogResult.OK,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(50, 56, 72),
                ForeColor = Color.FromArgb(220, 226, 238)
            };
            btnClear.FlatAppearance.BorderSize = 0;
            btnClear.Click += delegate
            {
                SelectedUtc = null;
                Cleared = true;
            };

            var btnCancel = new Button
            {
                Text = "취소",
                Left = 208,
                Top = 82,
                Width = 76,
                Height = 28,
                DialogResult = DialogResult.Cancel,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(42, 47, 60),
                ForeColor = Color.FromArgb(200, 208, 224)
            };
            btnCancel.FlatAppearance.BorderSize = 0;

            AcceptButton = btnSave;
            CancelButton = btnCancel;

            Controls.Add(label);
            Controls.Add(_picker);
            Controls.Add(btnClear);
            Controls.Add(btnSave);
            Controls.Add(btnCancel);
        }
    }
}
