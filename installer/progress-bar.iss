{ Included at the end of Orchard.iss [Code]. Draws the Installing page's progress bar in the brand kit's colours
  (Ink on Zinc 200 in light, Paper on Zinc 800 in dark), as a thin rounded bar like the app's own, in place of the
  Windows green one. Inno keeps updating its own bar underneath; this one copies its position. }
var
  BarTrack, BarFill: TPanel;

function CreateRoundRectRgn(X1, Y1, X2, Y2, W, H: Integer): THandle;
  external 'CreateRoundRectRgn@gdi32.dll stdcall';
function SetWindowRgn(Wnd: HWND; Rgn: THandle; Redraw: BOOL): Integer;
  external 'SetWindowRgn@user32.dll stdcall';

procedure InitializeWizard;
var
  G: TNewProgressBar;
  H: Integer;
begin
  G := WizardForm.ProgressGauge;
  H := ScaleY(8);
  BarTrack := TPanel.Create(WizardForm);
  BarTrack.Parent := G.Parent;
  BarTrack.SetBounds(G.Left, G.Top + (G.Height - H) div 2, G.Width, H);
  BarTrack.BevelOuter := bvNone;
  BarTrack.ParentBackground := False;
  BarTrack.StyleElements := BarTrack.StyleElements - [seClient];
  BarTrack.Visible := False;
  BarFill := TPanel.Create(WizardForm);
  BarFill.Parent := BarTrack;
  BarFill.SetBounds(0, 0, 0, H);
  BarFill.BevelOuter := bvNone;
  BarFill.ParentBackground := False;
  BarFill.StyleElements := BarFill.StyleElements - [seClient];
  if IsDarkInstallMode then
  begin
    BarTrack.Color := StrToColor('#27272A');
    BarFill.Color := StrToColor('#FAFAFA');
  end
  else
  begin
    BarTrack.Color := StrToColor('#E4E4E7');
    BarFill.Color := StrToColor('#09090B');
  end;
  { Round both ends; the fill is clipped by the track, so it starts rounded too. }
  SetWindowRgn(BarTrack.Handle, CreateRoundRectRgn(0, 0, BarTrack.Width + 1, H + 1, H, H), True);
end;

procedure SyncProgressBar;
var
  G: TNewProgressBar;
begin
  G := WizardForm.ProgressGauge;
  BarTrack.Visible := WizardForm.CurPageID = wpInstalling;
  G.Visible := False;
  if G.Max > G.Min then
    BarFill.Width := MulDiv(BarTrack.Width, G.Position - G.Min, G.Max - G.Min);
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  SyncProgressBar;
  { The Ready page is off, so the Welcome page's button starts the install: call it Install, not Next. }
  if CurPageID = wpWelcome then
    WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall);
end;

procedure CurInstallProgressChanged(CurProgress, MaxProgress: Integer);
begin
  SyncProgressBar;
  if MaxProgress > 0 then
    BarFill.Width := MulDiv(BarTrack.Width, CurProgress, MaxProgress);
end;
