using System;
using System.IO;
using ServisLegko.Core.Checklist;

namespace RepairAlert;

/// <summary>
/// Хранение чеклистов на компьютере мастера (модуль «Чеклист iPhone», 2.46):
/// конфиг пунктов — checklist.config.json рядом с EXE (создаётся с набором по умолчанию,
/// если отсутствует); черновики и сохранённые результаты — в %LocalAppData%\RepairAlert\Checklists.
/// Все записи атомарные (TextFileStore в Core). Сетевая отправка менеджеру — отдельный шаг,
/// здесь только локальные файлы.
/// </summary>
internal static class ChecklistService
{
    private static ChecklistConfig? _config;
    private static ChecklistDraftStore? _drafts;
    private static ChecklistDraftStore? _results;

    /// <summary>Список пунктов из checklist.config.json рядом с программой.</summary>
    public static ChecklistConfig Config =>
        _config ??= ChecklistConfigStore.LoadOrCreateDefault(
            Path.Combine(AppContext.BaseDirectory, "checklist.config.json"));

    private static string RootDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RepairAlert", "Checklists");

    private static ChecklistDraftStore Drafts =>
        _drafts ??= new ChecklistDraftStore(Path.Combine(RootDirectory, "Drafts"));

    private static ChecklistDraftStore Results =>
        _results ??= new ChecklistDraftStore(Path.Combine(RootDirectory, "Results"));

    /// <summary>Сохранённый (не черновик) чеклист фазы есть — метка «не заполнен» не нужна.</summary>
    public static bool HasResult(string orderId, string phase) =>
        Results.Load(orderId, phase) is not null;

    public static ChecklistResult? LoadResult(string orderId, string phase) =>
        Results.Load(orderId, phase);

    public static void SaveResult(ChecklistResult result)
    {
        try { Results.Save(result); }
        catch (Exception ex) { AppLog.Error("Не удалось сохранить чеклист " + result.OrderId, ex); }
    }

    /// <summary>Черновик: приоритетнее сохранённого результата — в нём могут быть
    /// правки, которые мастер не сохранил.</summary>
    public static ChecklistResult? LoadDraftOrResult(string orderId, string phase) =>
        Drafts.Load(orderId, phase) ?? Results.Load(orderId, phase);

    public static void SaveDraft(ChecklistResult draft)
    {
        try { Drafts.Save(draft); }
        catch (Exception ex) { AppLog.Error("Не удалось сохранить черновик чеклиста " + draft.OrderId, ex); }
    }

    public static void DeleteDraft(string orderId, string phase)
    {
        try { Drafts.Delete(orderId, phase); } catch { }
    }

    /// <summary>Имя мастера для поля master результата: как в чате подпись «Мастер»
    /// не персональна, берём имя пользователя Windows — оно же у менеджеров в hello.</summary>
    public static string MasterName =>
        Environment.UserName is { Length: > 0 } name ? name : "Мастер";
}
