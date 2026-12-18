namespace Ac2Revit;

internal sealed record TransferAction(string Id, string Label, string Icon, string Hint, bool NeedsDocument)
{
    internal bool InRevit => Id is not ("AcExport" or "AcContinueSession" or "AcExchangeFolder");
    internal static readonly TransferAction[] All =
    [
        new("AcTransfer","Archicad\n→ Revit","transfer","Выгрузить открытый проект Archicad через Tapir и собрать его в Revit. JSON, IFC и отчёты сохраняются в папке обмена.",false),
        new("AcExport","Экспорт Archicad","export","Экспортировать JSON, IFC или оба формата; выбрать категории. Работает без открытой модели Revit.",false),
        new("AcExchangeFolder","Папка обмена","folder","Открыть файлы сеансов и отчёты.",false),
        new("AcContinueSession","Продолжить сеанс","resume","Восстановить JSON из архива и продолжить подготовку. Готовый IFC используется повторно; отсутствующий экспортируется после проверки источника.",false),
        new("AcBuildFrame","Собрать каркас","build","Новый RVT из последнего JSON + IFC. Оси, уровни, стены, плиты, колонны, балки и вырезы.",false),
        new("AcEnrich","Донасытить модель","import","Добавить остальные категории из исходного сеанса открытого каркаса.",true),
        new("AcBuildLatest","Собрать полностью","build","Сборка последней готовой выгрузки с выбором категорий.",false),
        new("AcPreview","Проверить JSON","preview","Выбрать manifest.json или pipeline.json и проверить план импорта.",true),
        new("AcImport","Импорт JSON","import","Выбрать подготовленный JSON и выполнить импорт в открытый проект Revit.",true),
        new("AcStructureJoins","Сопряжения каркаса","build","Проверить и соединить нативные колонны и ригели Ac2Revit с перекрытиями, стенами и друг с другом. Выделите пару для локальной проверки.",true),
    ];

    internal static string Pipe(int pid) => $"BotPlus.Ac2Revit.{typeof(TransferAction).Module.ModuleVersionId:N}.{pid}";
}
