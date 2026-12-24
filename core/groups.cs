using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace NiceSlop.Core;

/// <summary>
/// Пользовательская группа карт: идентификатор, отображаемое имя и список ID карт Workshop.
/// Хранится в настройках в списке custom_groups; не зависит от UI, хранилища и VPK.
/// </summary>
public sealed class GroupModel
{
    // Уникальный идентификатор группы вида "g" + 8 hex-символов (может быть задан явно).
    [JsonPropertyName("id")] public string Id { get; set; } = "";

    // Отображаемое имя (после нормализации — без крайних пробелов, не длиннее 40 символов).
    [JsonPropertyName("name")] public string Name { get; set; } = "";

    // ID карт Workshop, входящих в группу (без пустых и дубликатов).
    [JsonPropertyName("maps")] public List<string> Maps { get; set; } = new();
}

/// <summary>
/// Ошибка операций над группами. Машиночитаемый код лежит в Code и одновременно в Message:
/// "empty" (пустое имя/ID), "too_long" (имя длиннее 40 символов), "duplicate" (имя или ID заняты),
/// "missing" (группа не найдена). UI сопоставляет код с локализованным текстом.
/// </summary>
public sealed class GroupError : Exception
{
    // Короткий код ошибки: empty / too_long / duplicate / missing.
    public string Code { get; }

    public GroupError(string code) : base(code)
    {
        Code = code;
    }
}

/// <summary>
/// Чистые операции над списком групп (порт старого groups.py). Все функции изменяют переданный
/// список/объекты на месте там, где это указано, и не обращаются к диску и UI.
/// </summary>
public static class Groups
{
    // Максимальная длина имени группы в символах Unicode (как len() в Python).
    public const int MaxNameLength = 20;
    // Пользователь может создать не больше десяти собственных групп.
    public const int MaxGroups = 10;

    // Коды ошибок, которые бросаются через GroupError.
    public const string ErrorEmpty = "empty";
    public const string ErrorTooLong = "too_long";
    public const string ErrorDuplicate = "duplicate";
    public const string ErrorMissing = "missing";
    // Код ошибки превышения лимита количества групп.
    public const string ErrorLimit = "limit";

    /// <summary>Безопасно берёт строковое значение: bool/null/объекты дают пустую строку, строка обрезается.</summary>
    private static string AsText(string? value)
    {
        // Строки в C# уже типизированы; обрезаем крайние пробелы, null превращаем в пустую строку.
        return value is null ? "" : value.Trim();
    }

    /// <summary>Число символов Unicode (рун), а не UTF-16-кодовых единиц — как len() в старом коде.</summary>
    private static int RuneCount(string text)
    {
        // Перечисляем руны: суррогатная пара считается одним символом.
        return text.EnumerateRunes().Count();
    }

    /// <summary>Обрезает строку до первых max символов Unicode, не разрывая суррогатную пару.</summary>
    private static string TakeRunes(string text, int max)
    {
        // Быстрый путь: если UTF-16-длина не больше лимита, обрезать нечего.
        if (text.Length <= max)
        {
            return text;
        }
        // Медленный путь: собираем ровно max рун; лишние отбрасываем.
        var builder = new StringBuilder();
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (count >= max)
            {
                break;
            }
            builder.Append(rune.ToString());
            count++;
        }
        return builder.ToString();
    }

    /// <summary>
    /// Приводит произвольные сохранённые данные к чистому списку групп.
    /// Мусорные элементы (не объекты, без id/name, неверные типы) отбрасываются; id и ID карт
    /// обрезаются и дедуплицируются с сохранением первого вхождения; имя обрезается до 40 символов.
    /// Результат не разделяет изменяемые объекты с исходными данными.
    /// </summary>
    public static List<GroupModel> Normalize(JsonNode? raw)
    {
        var result = new List<GroupModel>();
        // Ожидается именно массив; всё остальное считается пустым списком.
        if (raw is not JsonArray array)
        {
            return result;
        }
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in array)
        {
            // Каждый элемент обязан быть JSON-объектом.
            if (node is not JsonObject item)
            {
                continue;
            }
            // id должен быть строкой; числа и прочее не принимаем (как старый normalize_groups).
            if (item["id"] is not JsonValue idValue || !idValue.TryGetValue<string>(out var rawId))
            {
                continue;
            }
            var gid = rawId.Trim();
            // Пустые и повторяющиеся id пропускаем.
            if (gid.Length == 0 || seenIds.Contains(gid))
            {
                continue;
            }
            // name обязан быть строкой.
            if (item["name"] is not JsonValue nameValue || !nameValue.TryGetValue<string>(out var rawName))
            {
                continue;
            }
            var name = rawName.Trim();
            if (name.Length == 0)
            {
                continue;
            }
            // Длинное имя не отбрасываем, а аккуратно укорачиваем до лимита.
            name = TakeRunes(name, MaxNameLength);
            var maps = new List<string>();
            var seenMaps = new HashSet<string>(StringComparer.Ordinal);
            // Карты читаем только из массива; не-строки и пустые значения игнорируем.
            if (item["maps"] is JsonArray rawMaps)
            {
                foreach (var mapNode in rawMaps)
                {
                    if (mapNode is not JsonValue mapValue || !mapValue.TryGetValue<string>(out var rawMap))
                    {
                        continue;
                    }
                    var text = rawMap.Trim();
                    if (text.Length == 0 || !seenMaps.Add(text))
                    {
                        continue;
                    }
                    maps.Add(text);
                }
            }
            result.Add(new GroupModel { Id = gid, Name = name, Maps = maps });
            seenIds.Add(gid);
            // Лишние группы сверх лимита в состояние не попадают.
            if (result.Count >= MaxGroups)
            {
                break;
            }
        }
        return result;
    }

    /// <summary>Возвращает живой объект группы с данным id или null, если группы нет.</summary>
    public static GroupModel? Find(List<GroupModel> groups, string? groupId)
    {
        var target = AsText(groupId);
        if (target.Length == 0)
        {
            return null;
        }
        // Сравнение id точное, без учёта регистра не делаем — id генерируются в нижнем регистре.
        foreach (var group in groups)
        {
            if (AsText(group.Id) == target)
            {
                return group;
            }
        }
        return null;
    }

    /// <summary>Отображаемое имя группы или пустая строка, если группы нет.</summary>
    public static string GroupName(List<GroupModel> groups, string? groupId)
    {
        var group = Find(groups, groupId);
        return group is null ? "" : group.Name ?? "";
    }

    /// <summary>Проверяет имя: null/пустое -> "empty"; длиннее 40 символов -> "too_long"; иначе имя без пробелов по краям.</summary>
    private static string ValidatedName(string? name)
    {
        if (name is null)
        {
            throw new GroupError(ErrorEmpty);
        }
        var clean = name.Trim();
        if (clean.Length == 0)
        {
            throw new GroupError(ErrorEmpty);
        }
        // Длину считаем в символах Unicode, как Python len().
        if (RuneCount(clean) > MaxNameLength)
        {
            throw new GroupError(ErrorTooLong);
        }
        return clean;
    }

    /// <summary>
    /// Проверяет уникальность имени без учёта регистра среди всех групп, кроме excludeId.
    /// Совпадение бросает GroupError("duplicate"); своё текущее имя при переименовании не мешает.
    /// </summary>
    private static void EnsureUniqueName(List<GroupModel> groups, string name, string? excludeId = null)
    {
        var key = name.ToLowerInvariant();
        var exclude = excludeId is null ? "" : AsText(excludeId);
        foreach (var group in groups)
        {
            // Переименовываемая группа сама с собой не сравнивается.
            if (exclude.Length > 0 && AsText(group.Id) == exclude)
            {
                continue;
            }
            var other = group.Name;
            if (other is not null && other.Trim().ToLowerInvariant() == key)
            {
                throw new GroupError(ErrorDuplicate);
            }
        }
    }

    /// <summary>
    /// Добавляет новую пустую группу и возвращает её. Имя проверяется на пустоту, длину и дубликат
    /// (без учёта регистра). Если groupId не задан, генерируется уникальный "g" + 8 hex-символов;
    /// явный id должен быть непустым и не занятым.
    /// </summary>
    public static GroupModel Create(List<GroupModel> groups, string? name, string? groupId = null)
    {
        // Лимит количества проверяем до имени: десятую группу создать ещё можно,
        // одиннадцатую — уже нет.
        if (groups.Count >= MaxGroups)
        {
            throw new GroupError(ErrorLimit);
        }
        var cleanName = ValidatedName(name);
        EnsureUniqueName(groups, cleanName);
        string gid;
        if (groupId is null)
        {
            // Генерируем случайный id и защищаемся от (крайне маловероятного) совпадения.
            var existing = new HashSet<string>(groups.Select(group => AsText(group.Id)), StringComparer.Ordinal);
            do
            {
                gid = "g" + Guid.NewGuid().ToString("N")[..8];
            }
            while (existing.Contains(gid));
        }
        else
        {
            gid = AsText(groupId);
            if (gid.Length == 0)
            {
                throw new GroupError(ErrorEmpty);
            }
            if (Find(groups, gid) is not null)
            {
                throw new GroupError(ErrorDuplicate);
            }
        }
        // Новая группа всегда пустая; списки карт заполняются через SetMapGroups.
        var group = new GroupModel { Id = gid, Name = cleanName, Maps = new List<string>() };
        groups.Add(group);
        return group;
    }

    /// <summary>
    /// Переименовывает существующую группу на месте и возвращает её. Если группы нет — "missing";
    /// имя проверяется так же, как при создании; собственная старая имя не считается дубликатом.
    /// </summary>
    public static GroupModel Rename(List<GroupModel> groups, string? groupId, string? name)
    {
        var group = Find(groups, groupId);
        if (group is null)
        {
            throw new GroupError(ErrorMissing);
        }
        var cleanName = ValidatedName(name);
        EnsureUniqueName(groups, cleanName, excludeId: group.Id);
        group.Name = cleanName;
        return group;
    }

    /// <summary>Удаляет группу и возвращает её; если группы нет — null. Сами карты не затрагиваются.</summary>
    public static GroupModel? Delete(List<GroupModel> groups, string? groupId)
    {
        var target = AsText(groupId);
        if (target.Length == 0)
        {
            return null;
        }
        for (var index = 0; index < groups.Count; index++)
        {
            if (AsText(groups[index].Id) == target)
            {
                var removed = groups[index];
                groups.RemoveAt(index);
                return removed;
            }
        }
        return null;
    }

    /// <summary>Возвращает id групп, в которые входит карта, в порядке групп.</summary>
    public static List<string> GroupsForMap(List<GroupModel> groups, string? pid)
    {
        var target = AsText(pid);
        var result = new List<string>();
        if (target.Length == 0)
        {
            return result;
        }
        foreach (var group in groups)
        {
            var gid = AsText(group.Id);
            if (gid.Length == 0)
            {
                continue;
            }
            // Карта может быть записана с пробелами — сравниваем обрезанные значения.
            if (group.Maps is not null && group.Maps.Any(value => AsText(value) == target))
            {
                result.Add(gid);
            }
        }
        return result;
    }

    /// <summary>Возвращает множество ID карт одной группы (пустое, если группы нет).</summary>
    public static HashSet<string> GroupMapIds(List<GroupModel> groups, string? groupId)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var group = Find(groups, groupId);
        if (group?.Maps is null)
        {
            return result;
        }
        foreach (var value in group.Maps)
        {
            var text = AsText(value);
            if (text.Length > 0)
            {
                result.Add(text);
            }
        }
        return result;
    }

    /// <summary>
    /// Делает карту участником ровно выбранных групп: из невыбранных удаляет, в выбранные
    /// добавляет (если её там ещё нет), сохраняя порядок остальных карт. Неизвестные и повторные
    /// id игнорируются. Возвращает имена групп, в которых карта теперь состоит, в порядке групп.
    /// </summary>
    public static List<string> SetMapGroups(List<GroupModel> groups, string? pid, IEnumerable<string>? selectedIds)
    {
        var target = AsText(pid);
        var names = new List<string>();
        if (target.Length == 0)
        {
            return names;
        }
        // Собираем множество выбранных id (пустые отбрасываем). null означает «ни в одной группе».
        var selected = new HashSet<string>(StringComparer.Ordinal);
        if (selectedIds is not null)
        {
            foreach (var value in selectedIds)
            {
                var text = AsText(value);
                if (text.Length > 0)
                {
                    selected.Add(text);
                }
            }
        }
        foreach (var group in groups)
        {
            var gid = AsText(group.Id);
            // Список карт в типизированной модели не бывает null, но подстрахуемся на случай ручной правки.
            group.Maps ??= new List<string>();
            if (gid.Length > 0 && selected.Contains(gid))
            {
                // В выбранной группе карта должна быть ровно один раз; порядок существующих сохраняем.
                if (!group.Maps.Any(value => AsText(value) == target))
                {
                    group.Maps.Add(target);
                }
                var name = group.Name;
                if (!string.IsNullOrWhiteSpace(name))
                {
                    names.Add(name);
                }
            }
            else
            {
                // Из невыбранной группы убираем все вхождения карты (включая записанные с пробелами).
                group.Maps = group.Maps.Where(value => AsText(value) != target).ToList();
            }
        }
        return names;
    }

    /// <summary>Удобная перегрузка: одна выбранная группа (строкой), либо null — убрать карту из всех групп.</summary>
    public static List<string> SetMapGroups(List<GroupModel> groups, string? pid, string? selectedId)
    {
        // Строку превращаем в одноэлементный набор; null — пустой набор.
        IEnumerable<string>? ids = selectedId is null ? null : new[] { selectedId };
        return SetMapGroups(groups, pid, ids);
    }
}
