{ Included at the end of Orchard.iss [Code]. Draws the Installing page's progress bar in the brand kit's colours
  (Ink on Zinc 200 in light, Paper on Zinc 800 in dark), as a thin bar with round ends like the app's own, in place
  of the Windows green one. Inno keeps updating its own bar underneath; this one copies its position. Below the bar
  it puts the fading keyboard (CreateKeys). }
var
  BarTrack, BarFill: TPanel;
  { The round ends. Windows cuts a window to a shape only in whole pixels, which left the ends jagged and unlike
    each other, so they are small pictures drawn with soft edges: each end of the track in the track's colour and
    in the fill's, and the end that travels with the fill. }
  EndL, EndLFill, EndR, EndRFill, EndFill: TBitmapImage;
  Keys: TBitmapImage;

{ Parts of Fg in 16 over Bg. Colours are $BBGGRR. }
function Mix(Fg, Bg: TColor; Parts: Integer): TColor;
begin
  Result := ((Fg and $FF) * Parts + (Bg and $FF) * (16 - Parts)) div 16
    or ((((Fg shr 8) and $FF) * Parts + ((Bg shr 8) and $FF) * (16 - Parts)) div 16) shl 8
    or ((((Fg shr 16) and $FF) * Parts + ((Bg shr 16) and $FF) * (16 - Parts)) div 16) shl 16;
end;

{ Half a disc as high as the bar, Fg on Bg, its edge softened by 16 samples in each pixel. The flat side is on the
  right, or on the left with Flip. }
function CreateEnd(Parent: TWinControl; Left, Top, H: Integer; Fg, Bg: TColor; Flip: Boolean): TBitmapImage;
var
  X, Y, I, J, N, W, DX, DY: Integer;
begin
  W := (H + 1) div 2;
  Result := TBitmapImage.Create(WizardForm);
  Result.Parent := Parent;
  Result.SetBounds(Left, Top, W, H);
  Result.Bitmap.Width := W;
  Result.Bitmap.Height := H;
  for Y := 0 to H - 1 do
    for X := 0 to W - 1 do
    begin
      N := 0;
      for J := 0 to 3 do
        for I := 0 to 3 do
        begin
          { In eighths of a pixel, from the disc's centre. }
          DX := 8 * X + 2 * I + 1 - 4 * H;
          DY := 8 * Y + 2 * J + 1 - 4 * H;
          if DX * DX + DY * DY <= 16 * H * H then
            N := N + 1;
        end;
      if Flip then
        Result.Bitmap.Canvas.Pixels[W - 1 - X, Y] := Mix(Fg, Bg, N)
      else
        Result.Bitmap.Canvas.Pixels[X, Y] := Mix(Fg, Bg, N);
    end;
end;

{ The keyboard at the foot of the Installing page: the Welcome sidebar's keys as a whole Magic Keyboard, as wide as
  the bar and fading out towards it (images\keys-*.png, by tools/logo/make-installer-art.ts). One file per Windows
  scale, drawn at that size and never stretched: Setup takes the widest one that fits and centres it. The files are
  not installed; Setup reads the one it needs from itself (Flags: dontcopy in Orchard.iss). Art only: if the file
  cannot be read or the page is too short for it, the page is as it was without it. }
function KeysWidth(Room: Integer): Integer;
begin
  if Room >= 834 then Result := 834
  else if Room >= 695 then Result := 695
  else if Room >= 626 then Result := 626
  else if Room >= 487 then Result := 487
  else if Room >= 417 then Result := 417
  else Result := 0;
end;

procedure CreateKeys(G: TNewProgressBar);
var
  W: Integer;
  Name: String;
begin
  W := KeysWidth(G.Width);
  if W = 0 then
    exit;
  if IsDarkInstallMode then
    Name := 'keys-dark-' + IntToStr(W) + '.png'
  else
    Name := 'keys-' + IntToStr(W) + '.png';
  try
    ExtractTemporaryFile(Name);
    Keys := TBitmapImage.Create(WizardForm);
    Keys.Parent := G.Parent;
    Keys.BackColor := clNone;
    Keys.AutoSize := True;
    Keys.PngImage.LoadFromFile(ExpandConstant('{tmp}\' + Name));
    Keys.Left := G.Left + (G.Width - Keys.Width) div 2;
    { As far above the line over the buttons as the sidebar's keyboard is above the window's foot. }
    Keys.Top := G.Parent.Height - Keys.Height - ScaleY(8);
    Keys.Anchors := [akLeft, akBottom];
    { Its top edge is see-through, so it may come close to the bar. On a page too short for that, leave it out. }
    Keys.Visible := Keys.Top >= G.Top + G.Height + ScaleY(8);
  except
    Log('The Installing page keyboard was not loaded: ' + GetExceptionMessage);
  end;
end;

function GetSysColor(Index: Integer): Cardinal;
  external 'GetSysColor@user32.dll stdcall';

{ The Installing page's own colour, which the ends of the bar are drawn on. In light mode the page says clWindow, a
  Windows system colour (its top byte is set), not a real one: mixed as it is, the ends came out almost black and
  the bar looked square. Ask Windows what that colour is. }
function PageColor: TColor;
begin
  Result := WizardForm.InstallingPage.Color;
  if Result < 0 then
    Result := GetSysColor(Result and $FF);
end;

procedure InitializeWizard;
var
  G: TNewProgressBar;
  H, W, T: Integer;
  Track, Fill, Page: TColor;
begin
  G := WizardForm.ProgressGauge;
  H := ScaleY(8);
  W := (H + 1) div 2;
  T := G.Top + (G.Height - H) div 2;
  if IsDarkInstallMode then
  begin
    Track := StrToColor('#27272A');
    Fill := StrToColor('#FAFAFA');
  end
  else
  begin
    Track := StrToColor('#E4E4E7');
    Fill := StrToColor('#09090B');
  end;
  Page := PageColor;
  { The track's straight part, between its two ends. The fill grows inside it. }
  BarTrack := TPanel.Create(WizardForm);
  BarTrack.Parent := G.Parent;
  BarTrack.SetBounds(G.Left + W, T, G.Width - 2 * W, H);
  BarTrack.BevelOuter := bvNone;
  BarTrack.ParentBackground := False;
  BarTrack.StyleElements := BarTrack.StyleElements - [seClient];
  BarTrack.Color := Track;
  BarTrack.Visible := False;
  BarFill := TPanel.Create(WizardForm);
  BarFill.Parent := BarTrack;
  BarFill.SetBounds(0, 0, 0, H);
  BarFill.BevelOuter := bvNone;
  BarFill.ParentBackground := False;
  BarFill.StyleElements := BarFill.StyleElements - [seClient];
  BarFill.Color := Fill;
  EndFill := CreateEnd(BarTrack, 0, 0, H, Fill, Track, True);
  EndL := CreateEnd(G.Parent, G.Left, T, H, Track, Page, False);
  EndLFill := CreateEnd(G.Parent, G.Left, T, H, Fill, Page, False);
  EndR := CreateEnd(G.Parent, G.Left + G.Width - W, T, H, Track, Page, True);
  EndRFill := CreateEnd(G.Parent, G.Left + G.Width - W, T, H, Fill, Page, True);
  CreateKeys(G);
end;

{ Shows Pos of Max. The fill is never shorter than a dot, and takes the track's right end as its own when it
  gets there. }
procedure ShowProgress(Pos, Max: Integer);
var
  W, Whole, P: Integer;
begin
  W := EndL.Width;
  Whole := BarTrack.Width + 2 * W;
  if (Max <= 0) or (Pos <= 0) then
    P := 0
  else
  begin
    P := MulDiv(Whole, Pos, Max);
    if P < 2 * W then
      P := 2 * W;
    if P > Whole - W then
      P := Whole;
  end;
  if P = 0 then
    BarFill.Width := 0
  else
    BarFill.Width := P - 2 * W;
  EndFill.Left := BarFill.Width;
  EndFill.Visible := (P > 0) and (P < Whole);
  EndLFill.Visible := P > 0;
  EndL.Visible := P = 0;
  EndRFill.Visible := P = Whole;
  EndR.Visible := P < Whole;
end;

procedure SyncProgressBar;
var
  G: TNewProgressBar;
begin
  G := WizardForm.ProgressGauge;
  BarTrack.Visible := WizardForm.CurPageID = wpInstalling;
  G.Visible := False;
  if G.Max > G.Min then
    ShowProgress(G.Position - G.Min, G.Max - G.Min);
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
    ShowProgress(CurProgress, MaxProgress);
end;
