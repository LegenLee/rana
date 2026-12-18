using System.Globalization;

namespace Rana.Core.Projects;

/// <summary>작업 번호 (RANA-123). 프로젝트 키와 프로젝트 안의 순번을 잇는다. 사람과 LLM이 작업을 부르는 이름이다.</summary>
public static class TaskNumber
{
    public static string Format(string projectKey, int number) => string.Create(CultureInfo.InvariantCulture, $"{projectKey}-{number}");

    /// <summary>키의 대소문자는 가리지 않는다. 꼴이 맞지 않으면 null이다.</summary>
    public static (string ProjectKey, int Number)? Parse(string text)
    {
        var dash = text.IndexOf('-', StringComparison.Ordinal);
        if (dash < 0
            || ProjectKey.Validate(text[..dash]) != ProjectKeyValidation.Valid
            || !int.TryParse(text[(dash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            || number < 1)
        {
            return null;
        }

        return (ProjectKey.Normalize(text[..dash]), number);
    }
}
