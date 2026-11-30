namespace HomeSpeaker.Server2.Services.Ui;

public sealed record Toast(long Id, string Message, ToastKind Kind, TimeSpan Duration);
