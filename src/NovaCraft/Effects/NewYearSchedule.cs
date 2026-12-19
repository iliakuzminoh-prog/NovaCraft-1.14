namespace NovaCraft.Effects;

/// <summary>
/// Когда показывать новогоднее оформление. Логика без WinForms, поэтому её проверяют юнит-тесты.
/// </summary>
public static class NewYearSchedule
{
    /// <summary>Ёлка в углу окна: с 20 декабря по 10 января включительно.</summary>
    public static bool IsTreeSeason(DateTime localNow)
    {
        var d = localNow.Date;
        return (d.Month == 12 && d.Day >= 20) || (d.Month == 1 && d.Day <= 10);
    }

    /// <summary>Салюты: первые 60 секунд после полуночи 1 января по местному времени.</summary>
    public static bool IsFireworksMinute(DateTime localNow)
    {
        return localNow.Month == 1 && localNow.Day == 1
            && localNow.Hour == 0 && localNow.Minute == 0;
    }

    /// <summary>Длительность салютов в секундах.</summary>
    public const int FireworksSeconds = 60;

    /// <summary>
    /// Сколько секунд салютов осталось на момент <paramref name="localNow"/>, либо 0.
    /// Окно длится <see cref="FireworksSeconds"/> секунд от начала минуты 00:00:00 1 января.
    /// </summary>
    public static int FireworksSecondsLeft(DateTime localNow)
    {
        if (localNow.Month != 1 || localNow.Day != 1 || localNow.Hour != 0) return 0;
        var elapsed = localNow.Minute * 60 + localNow.Second;
        return elapsed < FireworksSeconds ? FireworksSeconds - elapsed : 0;
    }

    /// <summary>
    /// Слабый компьютер: меньше 6 ГБ доступной памяти или не больше 4 ядер.
    /// На таком ПК салюты короче по числу искр и реже, а частота кадров ниже.
    /// Ёлка на слабом ПК остаётся: она рисуется один раз и почти ничего не стоит.
    /// </summary>
    public static bool IsLowEnd(long totalAvailableMemoryBytes, int processorCount)
    {
        const long sixGb = 6L * 1024 * 1024 * 1024;
        return totalAvailableMemoryBytes < sixGb || processorCount <= 4;
    }
}
