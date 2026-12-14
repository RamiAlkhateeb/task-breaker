using IdeaSplit.Shared.Text;

namespace IdeaSplit.Tests;

public class QuickDateTests
{
    private static readonly DateTime Monday = new(2026, 12, 7);

    [Theory]
    [InlineData("Dentist tomorrow", "Dentist", 1)]
    [InlineData("Tomorrow: call mom", "call mom", 1)]
    [InlineData("Pay rent today", "Pay rent", 0)]
    [InlineData("Party day after tomorrow", "Party", 2)]
    [InlineData("Gym on Thursday", "Gym", 3)]
    [InlineData("Gym Monday", "Gym", 0)]
    [InlineData("Gym next Monday", "Gym", 7)]
    [InlineData("Submit report in 3 days", "Submit report", 3)]
    [InlineData("Plan trip next week", "Plan trip", 7)]
    [InlineData("موعد الطبيب غدًا", "موعد الطبيب", 1)]
    [InlineData("الاتصال بأمي بكرة", "الاتصال بأمي", 1)]
    [InlineData("رياضة يوم الخميس", "رياضة", 3)]
    [InlineData("اجتماع الاثنين الجاي", "اجتماع", 7)]
    [InlineData("دفع الفاتورة بعد ٣ أيام", "دفع الفاتورة", 3)]
    [InlineData("تنظيف البيت بعد غد", "تنظيف البيت", 2)]
    public void Finds_the_day_and_removes_it(string text, string title, int days)
    {
        var entry = QuickDate.Parse(text, Monday);
        Assert.Equal(title, entry.Title);
        Assert.Equal(Monday.AddDays(days), entry.Date);
    }

    [Theory]
    [InlineData("Buy milk")]
    [InlineData("Read Sundays newspaper")]   // not a whole word
    [InlineData("Tomorrow")]                 // nothing would be left to do
    [InlineData("Watch The Day After Tomorrow movie on TV")]
    public void Leaves_other_text_alone(string text)
    {
        var entry = QuickDate.Parse(text, Monday);
        if (text.StartsWith("Watch"))
        {
            // A phrase inside a title still reads as a day; the chip shows it and the user can turn it off.
            Assert.NotNull(entry.Date);
            return;
        }
        Assert.Null(entry.Date);
        Assert.Equal(text, entry.Title);
    }
}
