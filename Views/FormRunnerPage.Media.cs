using Microsoft.Maui.Controls.Shapes;
using MilaCollect.Models;
using MilaCollect.Resources.Styles;
using MilaCollect.Services;

namespace MilaCollect.Views;

/// <summary>Perguntas de foto, áudio e localização, e a gravação/localização da entrevista.</summary>
public partial class FormRunnerPage
{
    // Gravação de uma pergunta em andamento (só uma por vez): função que para e grava.
    private Func<Task>? _stopQuestionRecording;

    // Gravação da entrevista inteira.
    private AudioRecorder? _interviewRecorder;
    private string? _interviewPartFile;
    private IDispatcherTimer? _interviewTimer;
    private bool _forceSave;

    // ===================== Ajudantes visuais =====================

    private Border IconPill(string text, Geometry icon, Action onTap, bool filled = false, bool danger = false)
    {
        var color = filled ? Colors.White : danger ? R("Danger") : R("Green800");
        var pill = new Border
        {
            BackgroundColor = filled ? R("Green700") : R("Green100"),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 22 },
            Padding = new Thickness(16, 10),
            HorizontalOptions = LayoutOptions.Start,
            Content = new HorizontalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    new Microsoft.Maui.Controls.Shapes.Path
                    {
                        Data = icon, Fill = color, WidthRequest = 20, HeightRequest = 20,
                        Aspect = Stretch.Uniform, VerticalOptions = LayoutOptions.Center
                    },
                    new Label
                    {
                        Text = text, TextColor = color, FontSize = 15, FontFamily = "OpenSansSemibold",
                        VerticalOptions = LayoutOptions.Center
                    }
                }
            }
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => onTap();
        pill.GestureRecognizers.Add(tap);
        return pill;
    }

    private Label SmallLink(string text, Action onTap, bool danger = false)
    {
        var l = new Label
        {
            Text = text, FontSize = 14, FontFamily = "OpenSansSemibold",
            TextColor = danger ? R("Danger") : R("Green700"), Padding = new Thickness(4, 6)
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => onTap();
        l.GestureRecognizers.Add(tap);
        return l;
    }

    /// <summary>Garante um registro (rascunho) para nomear a pasta e os arquivos. No modo teste: null.</summary>
    private async Task<int?> EnsureResponseIdAsync()
    {
        if (_isPreview) return null;
        if (_responseId.HasValue) return _responseId;
        _dirty = true;
        _forceSave = true;
        try { await SaveDraftAsync(); }
        finally { _forceSave = false; }
        return _responseId;
    }

    // ===================== Foto =====================

    private View BuildPhoto(Question question, string? existingValue)
    {
        var card = BuildCard();
        var body = new VerticalStackLayout { Spacing = 12 };
        card.Content = body;
        bool busy = false;

        void Refresh()
        {
            body.Children.Clear();
            var files = MediaValue.Photos(_answers.GetValueOrDefault(question.Id));
            int max = question.EffectiveMaxPhotos;

            if (files.Count > 0)
            {
                var flex = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
                for (int i = 0; i < files.Count; i++)
                {
                    int index = i;
                    var path = MediaService.PathFor(_responseId, files[i]);
                    var thumb = new Border
                    {
                        WidthRequest = 140, HeightRequest = 140, StrokeThickness = 0,
                        StrokeShape = new RoundRectangle { CornerRadius = 14 },
                        BackgroundColor = R("Surface"),
                        Content = new Image { Source = ImageSource.FromFile(path), Aspect = Aspect.AspectFill }
                    };
                    var links = new HorizontalStackLayout
                    {
                        Spacing = 4,
                        Children =
                        {
                            SmallLink("Refazer", async () => await TakeAsync(index)),
                            SmallLink("Remover", () =>
                            {
                                var list = MediaValue.Photos(_answers.GetValueOrDefault(question.Id));
                                if (index < list.Count) list.RemoveAt(index);
                                SetAnswer(question.Id, MediaValue.FormatPhotos(list));
                                Refresh();
                            }, danger: true)
                        }
                    };
                    flex.Children.Add(new VerticalStackLayout { Margin = new Thickness(0, 0, 12, 8), Children = { thumb, links } });
                }
                body.Children.Add(flex);
            }

            if (files.Count < max)
            {
                var row = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
                var cam = IconPill(files.Count == 0 ? "Tirar foto" : "Tirar outra", Icons.Camera, async () => await TakeAsync(null), filled: files.Count == 0);
                cam.Margin = new Thickness(0, 0, 10, 0);
                row.Children.Add(cam);
                if (question.AllowGallery)
                    row.Children.Add(IconPill("Galeria", Icons.Image, async () => await TakeAsync(null, gallery: true)));
                body.Children.Add(row);
            }

            body.Children.Add(new Label
            {
                Text = max == 1 ? (files.Count == 0 ? "Nenhuma foto ainda" : "Foto registrada")
                                : $"{files.Count} de {max} fotos",
                FontSize = 13, TextColor = R("TextMuted")
            });
        }

        async Task TakeAsync(int? replaceIndex, bool gallery = false)
        {
            if (busy) return;
            busy = true;
            try
            {
                FileResult? result;
                if (gallery)
                {
                    result = await MediaPicker.Default.PickPhotoAsync(new MediaPickerOptions { Title = "Escolha a foto" });
                }
                else
                {
                    if (!MediaPicker.Default.IsCaptureSupported)
                    {
                        await Sheets.AlertAsync("Câmera indisponível", "Este aparelho não tem câmera disponível.", icon: Icons.Camera);
                        return;
                    }
                    if (!await DevicePermissions.CameraAsync()) return;
                    result = await MediaPicker.Default.CapturePhotoAsync(new MediaPickerOptions { Title = question.Text });
                }
                if (result is null) return; // cancelou

                var rid = await EnsureResponseIdAsync();
                var name = MediaService.NextFreeName(rid, $"{MediaService.Prefix(rid)}_{question.Id}", ".jpg", numbered: true);
                await MediaService.SavePhotoAsync(result, MediaService.PathFor(rid, name));

                var list = MediaValue.Photos(_answers.GetValueOrDefault(question.Id));
                if (replaceIndex is int i && i < list.Count) list[i] = name;
                else list.Add(name);
                SetAnswer(question.Id, MediaValue.FormatPhotos(list));
                Refresh();
            }
            catch (PermissionException)
            {
                await DevicePermissions.CameraAsync();
            }
            catch (Exception ex)
            {
                await Sheets.AlertAsync("Não foi possível salvar a foto", ex.Message, icon: Icons.Warning);
            }
            finally
            {
                busy = false;
            }
        }

        Refresh();
        return card;
    }

    // ===================== Localização =====================

    private View BuildLocation(Question question, string? existingValue)
    {
        var card = BuildCard();
        var body = new VerticalStackLayout { Spacing = 12 };
        card.Content = body;

        var latValue = new Label { FontSize = 15, TextColor = R("TextDark"), HorizontalTextAlignment = TextAlignment.End };
        var lonValue = new Label { FontSize = 15, TextColor = R("TextDark"), HorizontalTextAlignment = TextAlignment.End };
        var accValue = new Label { FontSize = 15, TextColor = R("TextDark"), HorizontalTextAlignment = TextAlignment.End };
        var when = new Label { FontSize = 12, TextColor = R("TextMuted") };
        var spinner = new ActivityIndicator { Color = R("Green700"), IsRunning = false, IsVisible = false, HeightRequest = 22, WidthRequest = 22 };
        var buttonLabel = new Label { Text = "Atualizar localização", TextColor = Colors.White, FontSize = 15, FontFamily = "OpenSansSemibold", VerticalOptions = LayoutOptions.Center };
        Label? clear = null;

        View Row(string name, Label value)
        {
            var g = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, Padding = new Thickness(0, 2) };
            g.Add(new Label { Text = name, FontSize = 15, TextColor = R("TextMuted") }, 0, 0);
            g.Add(value, 1, 0);
            return g;
        }

        void Show()
        {
            var loc = MediaValue.ParseLocation(_answers.GetValueOrDefault(question.Id));
            const string none = "Ainda não definido";
            latValue.Text = loc?.Lat ?? none;
            lonValue.Text = loc?.Lon ?? none;
            accValue.Text = loc?.Accuracy is double a ? $"{Math.Round(a)} m" : none;
            foreach (var l in new[] { latValue, lonValue, accValue })
                l.TextColor = loc is null ? R("TextMuted") : R("TextDark");
            when.Text = loc is null ? "" : $"Capturada em {loc.CapturedAt:dd/MM/yyyy HH:mm}";
            when.IsVisible = loc != null;
            if (clear != null) clear.IsVisible = loc != null;
        }

        bool busy = false;
        var button = new Border
        {
            BackgroundColor = R("Green700"), StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 24 }, Padding = new Thickness(18, 12),
            Content = new HorizontalStackLayout
            {
                Spacing = 10, HorizontalOptions = LayoutOptions.Center,
                Children =
                {
                    new Microsoft.Maui.Controls.Shapes.Path { Data = Icons.MyLocation, Fill = Colors.White, WidthRequest = 22, HeightRequest = 22, Aspect = Stretch.Uniform, VerticalOptions = LayoutOptions.Center },
                    buttonLabel, spinner
                }
            }
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            if (busy) return;
            busy = true;
            spinner.IsVisible = spinner.IsRunning = true;
            buttonLabel.Text = "Obtendo localização…";
            button.Opacity = 0.8;
            try
            {
                var value = await LocationCapture.CaptureAsync(question.DesiredAccuracyMeters);
                if (value != null) SetAnswer(question.Id, value);
            }
            finally
            {
                busy = false;
                spinner.IsVisible = spinner.IsRunning = false;
                buttonLabel.Text = "Atualizar localização";
                button.Opacity = 1;
                Show();
            }
        };
        button.GestureRecognizers.Add(tap);

        clear = SmallLink("Remover localização", () => { SetAnswer(question.Id, ""); Show(); }, danger: true);

        body.Children.Add(button);
        body.Children.Add(Row("Latitude", latValue));
        body.Children.Add(Row("Longitude", lonValue));
        body.Children.Add(Row("Precisão", accValue));
        body.Children.Add(when);
        if (question.DesiredAccuracyMeters is int d)
            body.Children.Add(new Label { Text = $"Precisão desejada: até {d} m. Funciona sem internet, pelo GPS.", FontSize = 12, TextColor = R("TextMuted") });
        body.Children.Add(clear);
        Show();
        return card;
    }

    // ===================== Áudio (tipo Áudio e "Gravar áudio da resposta") =====================

    private View BuildAudio(Question question, string key, string? title = null)
    {
        var card = BuildCard();
        var body = new VerticalStackLayout { Spacing = 10 };
        card.Content = body;
        int maxSeconds = question.EffectiveMaxAudioMinutes * 60;
        AudioRecorder? recorder = null;
        IDispatcherTimer? timer = null;

        void Refresh()
        {
            body.Children.Clear();
            if (title != null)
                body.Children.Add(new Label { Text = title, FontSize = 13, TextColor = R("TextMuted"), FontFamily = "OpenSansSemibold" });

            if (recorder != null)
            {
                var clock = new Label { FontSize = 22, FontFamily = "OpenSansSemibold", TextColor = R("Danger") };
                void Tick() => clock.Text = (recorder!.IsPaused ? "Pausado  " : "● ") + MediaValue.Duration((int)recorder.Elapsed.TotalSeconds)
                                           + $"  /  {question.EffectiveMaxAudioMinutes} min";
                Tick();
                timer?.Stop();
                timer = Dispatcher.CreateTimer();
                timer.Interval = TimeSpan.FromMilliseconds(500);
                timer.Tick += (_, _) => Tick();
                timer.Start();

                var row = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
                if (AudioRecorder.CanPause)
                {
                    var pause = IconPill(recorder.IsPaused ? "Continuar" : "Pausar", recorder.IsPaused ? Icons.Mic : Icons.Pause, () =>
                    {
                        if (recorder.IsPaused) recorder.Resume(); else recorder.Pause();
                        Refresh();
                    });
                    pause.Margin = new Thickness(0, 0, 10, 0);
                    row.Children.Add(pause);
                }
                row.Children.Add(IconPill("Parar", Icons.Stop, async () => await StopAsync(), filled: true));
                body.Children.Add(clock);
                body.Children.Add(row);
                return;
            }

            timer?.Stop();
            var audio = MediaValue.ParseAudio(_answers.GetValueOrDefault(key));
            if (audio is null)
            {
                body.Children.Add(IconPill("Gravar áudio", Icons.Mic, async () => await StartAsync(), filled: title == null));
                body.Children.Add(new Label { Text = $"Até {question.EffectiveMaxAudioMinutes} min.", FontSize = 12, TextColor = R("TextMuted") });
                return;
            }

            var path = MediaService.PathFor(_responseId, audio.File);
            bool playing = AudioPlayer.IsPlaying(path);
            var line = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
            var play = IconPill(playing ? "Parar" : "Ouvir", playing ? Icons.Stop : Icons.Play, () =>
            {
                try
                {
                    if (AudioPlayer.IsPlaying(path)) AudioPlayer.Stop(); else AudioPlayer.Play(path);
                }
                catch (Exception ex) { _ = Sheets.AlertAsync("Não foi possível tocar", ex.Message); }
                Refresh();
            });
            play.Margin = new Thickness(0, 0, 12, 0);
            line.Children.Add(play);
            line.Children.Add(new Label { Text = $"Áudio de {MediaValue.Duration(audio.Seconds)}", FontSize = 15, TextColor = R("TextDark"), VerticalOptions = LayoutOptions.Center });
            body.Children.Add(line);
            body.Children.Add(new HorizontalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    SmallLink("Regravar", async () =>
                    {
                        if (await Sheets.ConfirmAsync("Regravar o áudio?", "A gravação atual será substituída pela nova.", "Regravar", icon: Icons.Mic))
                            await StartAsync();
                    }),
                    SmallLink("Remover", async () =>
                    {
                        if (!await Sheets.ConfirmAsync("Remover o áudio?", "A gravação desta resposta será apagada.", "Remover", destructive: true, icon: Icons.Delete)) return;
                        AudioPlayer.Stop();
                        SetAnswer(key, "");
                        Refresh();
                    }, danger: true)
                }
            });
        }

        async Task StartAsync()
        {
            if (AudioRecorder.Active != null)
            {
                await Sheets.AlertAsync("Já existe uma gravação",
                    _interviewRecorder != null
                        ? "A entrevista inteira está sendo gravada. Pare a gravação da entrevista para gravar só esta resposta."
                        : "Pare a outra gravação antes de começar esta.", icon: Icons.Mic);
                return;
            }
            if (!await DevicePermissions.MicrophoneAsync()) return;
            AudioPlayer.Stop();
            try
            {
                var rid = await EnsureResponseIdAsync();
                var name = MediaService.NextFreeName(rid, $"{MediaService.Prefix(rid)}_{question.Id}", ".m4a", numbered: false);
                recorder = AudioRecorder.Start(MediaService.PathFor(rid, name), maxSeconds, foreground: false);
                recorder.MaxDurationReached += async () =>
                {
                    await StopAsync();
                    await Sheets.AlertAsync("Tempo máximo atingido", $"A gravação parou em {question.EffectiveMaxAudioMinutes} min e foi salva.", icon: Icons.Mic);
                };
                _stopQuestionRecording = StopAsync;
            }
            catch (Exception ex)
            {
                recorder = null;
                await Sheets.AlertAsync("Não foi possível gravar", ex.Message, icon: Icons.Warning);
            }
            Refresh();
        }

        async Task StopAsync()
        {
            var rec = recorder;
            if (rec is null) return;
            recorder = null;
            _stopQuestionRecording = null;
            timer?.Stop();
            int secs = rec.Stop();
            var name = System.IO.Path.GetFileName(rec.FilePath);
            if (secs > 0) SetAnswer(key, MediaValue.FormatAudio(name, secs));
            else
            {
                try { File.Delete(rec.FilePath); } catch { }
                await Sheets.AlertAsync("Gravação vazia", "Nada foi gravado. Tente de novo.", icon: Icons.Mic);
            }
            Refresh();
        }

        Refresh();
        return card;
    }

    /// <summary>Para a gravação de pergunta em andamento (ao trocar de bloco, sair ou finalizar).</summary>
    private async Task StopQuestionRecordingAsync()
    {
        if (_stopQuestionRecording is { } stop) await stop();
        AudioPlayer.Stop();
    }

    // ===================== Entrevista: localização e gravação inteira =====================

    private void BuildInterviewBar()
    {
        if (_form is null) return;
        InterviewBar.Children.Clear();
        InterviewBar.IsVisible = _form.RecordLocation || _form.RecordInterviewAudio;
        if (!InterviewBar.IsVisible) return;

        if (_form.RecordLocation) InterviewBar.Children.Add(BuildInterviewLocation());
        if (_form.RecordInterviewAudio) InterviewBar.Children.Add(BuildInterviewAudio());
    }

    private bool _interviewLocBusy;

    private View BuildInterviewLocation()
    {
        var loc = MediaValue.ParseLocation(_answers.GetValueOrDefault(FormDefinition.InterviewLocationKey));
        var text = _interviewLocBusy ? "Obtendo a localização da entrevista…"
                 : loc is null ? "Localização da entrevista não registrada"
                 : $"Local: {loc.Display}";
        var grid = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10 };
        grid.Add(new Microsoft.Maui.Controls.Shapes.Path { Data = Icons.LocationOn, Fill = R("Green700"), WidthRequest = 18, HeightRequest = 18, Aspect = Stretch.Uniform, VerticalOptions = LayoutOptions.Center }, 0, 0);
        grid.Add(new Label { Text = text, FontSize = 13, TextColor = R("TextDark"), VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation }, 1, 0);
        if (!_interviewLocBusy)
            grid.Add(SmallLink(loc is null ? "Registrar" : "Atualizar", async () => await CaptureInterviewLocationAsync(quiet: false)), 2, 0);
        return grid;
    }

    private async Task CaptureInterviewLocationAsync(bool quiet)
    {
        if (_interviewLocBusy) return;
        _interviewLocBusy = true;
        BuildInterviewBar();
        try
        {
            var value = await LocationCapture.CaptureAsync(null, quiet);
            if (value != null) SetAnswer(FormDefinition.InterviewLocationKey, value);
        }
        finally
        {
            _interviewLocBusy = false;
            BuildInterviewBar();
        }
    }

    private View BuildInterviewAudio()
    {
        var grid = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 10 };
        grid.Add(new Microsoft.Maui.Controls.Shapes.Path { Data = Icons.Mic, Fill = _interviewRecorder != null ? R("Danger") : R("Green700"), WidthRequest = 18, HeightRequest = 18, Aspect = Stretch.Uniform, VerticalOptions = LayoutOptions.Center }, 0, 0);

        var existing = MediaValue.ParseAudio(_answers.GetValueOrDefault(FormDefinition.InterviewAudioKey));
        var label = new Label { FontSize = 13, TextColor = R("TextDark"), VerticalOptions = LayoutOptions.Center };
        grid.Add(label, 1, 0);
        var actions = new HorizontalStackLayout { Spacing = 2 };
        grid.Add(actions, 2, 0);

        _interviewTimer?.Stop();
        if (_interviewRecorder is { } rec)
        {
            int before = existing?.Seconds ?? 0;
            void Tick() => label.Text = (rec.IsPaused ? "Gravação pausada · " : "Gravando a entrevista · ")
                                        + MediaValue.Duration(before + (int)rec.Elapsed.TotalSeconds);
            Tick();
            _interviewTimer = Dispatcher.CreateTimer();
            _interviewTimer.Interval = TimeSpan.FromMilliseconds(500);
            _interviewTimer.Tick += (_, _) => Tick();
            _interviewTimer.Start();
            if (AudioRecorder.CanPause)
                actions.Children.Add(SmallLink(rec.IsPaused ? "Continuar" : "Pausar", () =>
                {
                    if (rec.IsPaused) rec.Resume(); else rec.Pause();
                    BuildInterviewBar();
                }));
            actions.Children.Add(SmallLink("Parar", async () => await StopInterviewRecordingAsync()));
        }
        else if (existing is null)
        {
            var pending = PendingConsent;
            label.Text = pending is null ? "Gravação da entrevista" : "Gravação liberada após o aceite do termo";
            var link = SmallLink("Gravar", async () =>
            {
                if (PendingConsent is { } c)
                {
                    await Sheets.AlertAsync("Aguardando o aceite do termo",
                        $"A gravação só pode começar depois que o(a) participante marcar \"Li e concordo\" em \"{c.Text}\".", icon: Icons.Mic);
                    return;
                }
                await StartInterviewRecordingAsync();
            });
            if (pending != null) link.TextColor = R("TextMuted");
            actions.Children.Add(link);
        }
        else
        {
            var path = MediaService.PathFor(_responseId, existing.File);
            bool playing = AudioPlayer.IsPlaying(path);
            label.Text = $"Entrevista: {MediaValue.Duration(existing.Seconds)}";
            actions.Children.Add(SmallLink(playing ? "Parar" : "Ouvir", () =>
            {
                try { if (AudioPlayer.IsPlaying(path)) AudioPlayer.Stop(); else AudioPlayer.Play(path); }
                catch (Exception ex) { _ = Sheets.AlertAsync("Não foi possível tocar", ex.Message); }
                BuildInterviewBar();
            }));
            actions.Children.Add(SmallLink("Continuar", async () => await StartInterviewRecordingAsync()));
            actions.Children.Add(SmallLink("Remover", async () =>
            {
                if (!await Sheets.ConfirmAsync("Remover a gravação da entrevista?", "O áudio gravado até agora será apagado.", "Remover", destructive: true, icon: Icons.Delete)) return;
                AudioPlayer.Stop();
                SetAnswer(FormDefinition.InterviewAudioKey, "");
                BuildInterviewBar();
            }, danger: true));
        }
        return grid;
    }

    private async Task StartInterviewRecordingAsync()
    {
        if (_form is null || _interviewRecorder != null) return;
        if (AudioRecorder.Active != null)
        {
            await Sheets.AlertAsync("Já existe uma gravação", "Pare a gravação da pergunta antes de gravar a entrevista.", icon: Icons.Mic);
            return;
        }
        if (!await DevicePermissions.MicrophoneAsync()) return;
        await DevicePermissions.NotificationsAsync();
        AudioPlayer.Stop();

        try
        {
            var rid = await EnsureResponseIdAsync();
            var existing = MediaValue.ParseAudio(_answers.GetValueOrDefault(FormDefinition.InterviewAudioKey));
            int already = existing?.Seconds ?? 0;
            int max = _form.EffectiveInterviewAudioMaxMinutes * 60 - already;
            if (max <= 5)
            {
                await Sheets.AlertAsync("Tempo máximo atingido", $"A gravação da entrevista já tem {_form.EffectiveInterviewAudioMaxMinutes} min.", icon: Icons.Mic);
                return;
            }
            _interviewPartFile = MediaService.NextFreeName(rid, $"{MediaService.Prefix(rid)}_entrevista_parte", ".m4a", numbered: false);
            _interviewRecorder = AudioRecorder.Start(MediaService.PathFor(rid, _interviewPartFile), max, foreground: true);
            _interviewRecorder.MaxDurationReached += async () =>
            {
                await StopInterviewRecordingAsync();
                await Sheets.AlertAsync("Tempo máximo atingido", $"A gravação da entrevista parou em {_form.EffectiveInterviewAudioMaxMinutes} min e foi salva.", icon: Icons.Mic);
            };
        }
        catch (Exception ex)
        {
            _interviewRecorder = null;
            await Sheets.AlertAsync("Não foi possível gravar", ex.Message, icon: Icons.Warning);
        }
        BuildInterviewBar();
    }

    /// <summary>Para a gravação da entrevista e junta o trecho novo ao que já havia (um arquivo só).</summary>
    private async Task StopInterviewRecordingAsync()
    {
        var rec = _interviewRecorder;
        if (rec is null) return;
        _interviewRecorder = null;
        _interviewTimer?.Stop();
        int secs = rec.Stop();
        var part = rec.FilePath;

        if (secs <= 0)
        {
            try { File.Delete(part); } catch { }
            BuildInterviewBar();
            return;
        }

        try
        {
            var rid = _isPreview ? (int?)null : _responseId;
            var finalName = MediaService.NextFreeName(rid, $"{MediaService.Prefix(rid)}_entrevista", ".m4a", numbered: false);
            var finalPath = MediaService.PathFor(rid, finalName);
            var existing = MediaValue.ParseAudio(_answers.GetValueOrDefault(FormDefinition.InterviewAudioKey));
            var existingPath = existing is null ? null : MediaService.PathFor(rid, existing.File);

            if (existingPath != null && File.Exists(existingPath))
            {
                await Task.Run(() => AudioFiles.Concatenate(existingPath, part, finalPath));
                try { File.Delete(part); } catch { }
                // Rascunho: mantém o nome (r12_entrevista.m4a). Na edição de resposta finalizada o original
                // fica intacto até "Salvar alterações" (se descartar, volta a valer).
                if (_isDraftMode && !_isPreview)
                {
                    File.Delete(existingPath);
                    File.Move(finalPath, existingPath);
                    finalName = existing!.File;
                    finalPath = existingPath;
                }
            }
            else
            {
                File.Move(part, finalPath);
            }
            SetAnswer(FormDefinition.InterviewAudioKey, MediaValue.FormatAudio(finalName, AudioFiles.DurationSeconds(finalPath)));
        }
        catch (Exception ex)
        {
            await Sheets.AlertAsync("Erro ao salvar a gravação", ex.Message, icon: Icons.Warning);
        }
        BuildInterviewBar();
    }

    /// <summary>Para tudo que estiver gravando/tocando (antes de salvar, sair ou trocar de bloco).</summary>
    private async Task StopAllMediaAsync(bool includeInterview)
    {
        await StopQuestionRecordingAsync();
        if (includeInterview) await StopInterviewRecordingAsync();
    }

    /// <summary>Apaga arquivos que as respostas gravadas não usam mais (fotos refeitas, áudios removidos...).</summary>
    private void CleanupMedia(IReadOnlyDictionary<string, string> persistedAnswers)
    {
        if (_isPreview) { MediaService.DeletePreview(); return; }
        if (_responseId is int id) MediaService.CleanupUnreferenced(id, _form, persistedAnswers);
    }
}
