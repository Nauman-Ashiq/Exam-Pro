using System;
using System.Linq;

namespace ExamPro.WinForms.Admin;

/// <summary>A named question set offered when creating an exam: a subject plus a difficulty level.</summary>
public sealed record QuestionSet(string Name, string Subject, string Difficulty, string Chapters);

/// <summary>
/// The C++ question sets shown first in the exam editor. The 1,000 C++ MCQs are stored under one
/// subject, and their difficulty marks the part of the course they belong to, so each set is saved
/// as the exam's existing Subject + Difficulty settings (no extra database fields).
/// </summary>
public static class QuestionSets
{
    public const string CppSubject = "OOP C++";

    public static readonly QuestionSet[] All =
    {
        new("C++ (Fundamentals)", CppSubject, "Basic", "Ch 1–12: programming basics, I/O, control structures, arrays, structures, functions, pointers, strings"),
        new("C++ (OOP)", CppSubject, "Intermediate", "Ch 13–15: classes and objects, constructors, operator overloading, inheritance"),
        new("C++ (DS)", CppSubject, "Advanced", "Ch 16–19: polymorphism and virtual functions, templates, file handling, data structures"),
    };

    /// <summary>The set an exam's subject + difficulty corresponds to, if any.</summary>
    public static QuestionSet? Match(string? subject, string? difficulty) =>
        All.FirstOrDefault(s => string.Equals(s.Subject, subject ?? "", StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(s.Difficulty, difficulty ?? "", StringComparison.OrdinalIgnoreCase));

    /// <summary>Readable name for an exam's question selection (used in the Exams list).</summary>
    public static string Describe(string? subject, string? difficulty)
    {
        var set = Match(subject, difficulty);
        if (set != null) return set.Name;
        var s = string.IsNullOrEmpty(subject) ? "All subjects" : subject == CppSubject ? "C++ (all chapters)" : subject;
        return string.IsNullOrEmpty(difficulty) ? s : $"{s} · {difficulty}";
    }
}
