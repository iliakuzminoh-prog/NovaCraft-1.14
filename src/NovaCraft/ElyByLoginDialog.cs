using NovaCraft.Services;

namespace NovaCraft;

/// <summary>
/// Окно входа в Ely.by. Пароль отправляется на сервер Ely.by и нигде не сохраняется.
/// Лаунчер получает только токены сессии (см. <see cref="ElyBySession"/>).
/// </summary>
internal sealed class ElyByLoginDialog : Form
{
    private readonly TextBox _login = new() { Width = 300 };
    private readonly TextBox _password = new() { Width = 300, UseSystemPasswordChar = true };
    private readonly TextBox _code = new() { Width = 300, MaxLength = 8, Visible = false };
    private readonly Label _status = new() { AutoSize = false, Width = 300, Height = 44, ForeColor = Color.Firebrick };
    private readonly Button _submit = new() { Text = "Войти", Width = 140, Height = 36 };
    private readonly Button _cancel = new() { Text = "Отмена", Width = 100, Height = 36, DialogResult = DialogResult.Cancel };
    private readonly ElyByAuthClient _client;
    private readonly string _clientToken;

    public ElyBySession? Session { get; private set; }

    public ElyByLoginDialog(ElyByAuthClient client, string clientToken)
    {
        _client = client;
        _clientToken = clientToken;

        Text = "Вход в Ely.by";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(340, 330);
        Font = new Font("Segoe UI", 9.5f);
        AcceptButton = _submit;
        CancelButton = _cancel;

        var hint = new Label
        {
            Text = "Аккаунт Ely.by нужен только для серверов, которые его поддерживают.\r\nПароль не сохраняется.",
            AutoSize = false,
            Width = 300,
            Height = 44,
        };

        var y = 12;
        hint.Location = new Point(20, y); y += 52;
        AddRow("Логин или почта", _login, ref y);
        AddRow("Пароль", _password, ref y);
        _code.Location = new Point(20, y + 20);
        var codeLabel = new Label { Text = "Код двухфакторной аутентификации", AutoSize = true, Location = new Point(20, y) };
        codeLabel.Visible = false;
        _code.Tag = codeLabel;
        Controls.Add(codeLabel);
        y += 64;
        _status.Location = new Point(20, y); y += 48;
        _submit.Location = new Point(20, y);
        _cancel.Location = new Point(180, y);
        _submit.Click += async (_, _) => await SubmitAsync();

        Controls.AddRange(new Control[] { hint, _login, _password, _code, codeLabel, _status, _submit, _cancel });
        _login.Focus();
    }

    private void AddRow(string label, Control input, ref int y)
    {
        Controls.Add(new Label { Text = label, AutoSize = true, Location = new Point(20, y) });
        y += 20;
        input.Location = new Point(20, y);
        Controls.Add(input);
        y += 36;
    }

    private async Task SubmitAsync()
    {
        var login = _login.Text.Trim();
        var password = _password.Text;
        if (login.Length == 0 || password.Length == 0)
        {
            _status.Text = "Введите логин и пароль.";
            return;
        }

        var secret = _code.Visible && _code.Text.Trim().Length > 0
            ? password + ":" + _code.Text.Trim()
            : password;

        SetBusy(true);
        try
        {
            Session = await _client.AuthenticateAsync(login, secret, _clientToken);
            DialogResult = DialogResult.OK;
        }
        catch (ElyByAuthException ex) when (ex.Kind == ElyByAuthErrorKind.TwoFactorRequired)
        {
            _code.Visible = true;
            ((Label)_code.Tag!).Visible = true;
            _code.Focus();
            _status.Text = "Введите пароль и код из приложения-аутентификатора, затем нажмите «Войти».";
        }
        catch (ElyByAuthException ex)
        {
            _status.Text = ex.Kind switch
            {
                ElyByAuthErrorKind.InvalidCredentials => "Неверный логин или пароль.",
                ElyByAuthErrorKind.Network => "Нет связи с Ely.by. Проверьте интернет и попробуйте позже.",
                _ => "Ely.by не принял вход: " + ex.Message,
            };
        }
        catch (HttpRequestException)
        {
            _status.Text = "Нет связи с Ely.by. Проверьте интернет и попробуйте позже.";
        }
        finally
        {
            _password.Clear();
            _code.Clear();
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _submit.Enabled = !busy;
        _login.Enabled = !busy;
        _password.Enabled = !busy;
        _code.Enabled = !busy;
        _submit.Text = busy ? "Вход…" : "Войти";
        UseWaitCursor = busy;
    }
}
