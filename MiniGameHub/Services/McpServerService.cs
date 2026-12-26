using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using MiniGameHub.Models;

namespace MiniGameHub.Services;

public static class McpServerService
{
    private static readonly JsonSerializerOptions JsonOutOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    public static string GetMcpConfigJson()
    {
        string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MiniGameHub.exe");
        var configObj = new
        {
            mcpServers = new Dictionary<string, object>
            {
                ["minigame-hub-mcp"] = new
                {
                    command = exePath,
                    args = new[] { "--mcp" }
                }
            }
        };
        return JsonSerializer.Serialize(configObj, new JsonSerializerOptions { WriteIndented = true });
    }

    public static void EnsureMcpConfigExample()
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "mcp_config.example.json");
            if (!File.Exists(path))
            {
                File.WriteAllText(path, GetMcpConfigJson(), new UTF8Encoding(false));
            }
        }
        catch
        {
            // Ignore IO errors
        }
    }

    public static async Task RunAsync(CancellationToken cancellationToken = default)
    {
        var utf8NoBom = new UTF8Encoding(false);
        using var stdin = new StreamReader(Console.OpenStandardInput(), utf8NoBom, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        using var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8NoBom, bufferSize: 4096, leaveOpen: true) { AutoFlush = true };

        try
        {
            DocxQuizParserService.EnsureQuizFolderAndSamples();
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync($"[MCP Init Warning] {ex.Message}");
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            string? line;
            try
            {
                line = await stdin.ReadLineAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                await Console.Error.WriteLineAsync($"[MCP Read Error] {ex}");
                Environment.ExitCode = 1;
                break;
            }

            if (line == null) break;
            if (string.IsNullOrWhiteSpace(line)) continue;

            try
            {
                var req = JsonNode.Parse(line)?.AsObject();
                if (req == null) continue;

                string? method = req["method"]?.GetValue<string>();
                JsonNode? id = req["id"];

                // Notifications (no id) do not expect a response
                if (id == null)
                {
                    continue;
                }

                JsonNode? result = method switch
                {
                    "initialize" => HandleInitialize(),
                    "tools/list" => HandleToolsList(),
                    "tools/call" => HandleToolsCall(req["params"]?.AsObject()),
                    "ping" => new JsonObject(),
                    _ => null
                };

                var response = new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id.DeepClone()
                };

                if (result != null)
                {
                    response["result"] = result;
                }
                else
                {
                    response["error"] = new JsonObject
                    {
                        ["code"] = -32601,
                        ["message"] = $"Method not found: {method}"
                    };
                }

                await stdout.WriteLineAsync(response.ToJsonString(JsonOutOptions));
            }
            catch (Exception ex)
            {
                await Console.Error.WriteLineAsync($"[MCP Error] {ex.Message}");
            }
        }
    }

    private static JsonObject HandleInitialize()
    {
        return new JsonObject
        {
            ["protocolVersion"] = "2024-11-05",
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject()
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = "minigame-quiz-hub",
                ["version"] = UpdateService.CurrentVersion
            }
        };
    }

    private static JsonObject HandleToolsList()
    {
        var tools = new JsonArray
        {
            BuildTool("get_app_info",
                "Lấy thông tin ứng dụng Mini Game Hub (tên, phiên bản, thư mục gốc, thư mục đề trắc nghiệm).",
                EmptySchema()),

            BuildTool("get_app_status",
                "Kiểm tra trạng thái ứng dụng, phiên bản, số lượng file đề và trạng thái âm thanh.",
                EmptySchema()),

            BuildTool("list_games",
                "Liệt kê 4 chế độ trò chơi hiện có trong Mini Game Hub.",
                EmptySchema()),

            BuildTool("get_game_info",
                "Lấy thông tin chi tiết của một chế độ trò chơi (Quiz, RandomPicker, DuckRace, Lottery).",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["gameMode"] = new JsonObject
                        {
                            ["type"] = "string",
                            ["enum"] = new JsonArray("Quiz", "RandomPicker", "DuckRace", "Lottery"),
                            ["description"] = "Tên chế độ trò chơi"
                        }
                    },
                    ["required"] = new JsonArray("gameMode")
                }),

            BuildTool("list_quiz_files",
                "Liệt kê các file .docx đang có trong 3 thư mục ABCD, DungSai, TraLoiNgan.",
                EmptySchema()),

            BuildTool("list_exam_files",
                "Liệt kê các file đề .docx (có thể lọc theo loại ABCD, TrueFalse, ShortAnswer).",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["type"] = new JsonObject
                        {
                            ["type"] = "string",
                            ["enum"] = new JsonArray("Abcd", "TrueFalse", "ShortAnswer"),
                            ["description"] = "Loại đề (tùy chọn)"
                        }
                    }
                }),

            BuildTool("get_exam",
                "Đọc và phân tích nội dung câu hỏi thực tế từ một file .docx trong DeTracNghiem.",
                FileTargetSchema()),

            BuildTool("validate_exam",
                "Kiểm tra tính hợp lệ của file đề .docx (số câu, đáp án, lỗi định dạng).",
                FileTargetSchema()),

            BuildTool("get_exam_statistics",
                "Thống kê số lượng câu hỏi và phân loại trong một file đề .docx.",
                FileTargetSchema()),

            BuildTool("get_file_info",
                "Lấy thông tin kích thước, ngày sửa đổi và đường dẫn của một file đề .docx.",
                FileTargetSchema()),

            BuildTool("get_data_status",
                "Kiểm tra trạng thái dữ liệu: thư mục đề, số file, dung lượng và số preset đã lưu.",
                EmptySchema()),

            BuildTool("get_available_features",
                "Liệt kê các tính năng hiện có của Mini Game Hub.",
                EmptySchema()),

            BuildTool("get_audio_status",
                "Kiểm tra trạng thái âm thanh (đang tắt tiếng hay bật).",
                EmptySchema()),

            BuildTool("create_abcd_quiz_docx",
                "Tạo file .docx bộ câu hỏi trắc nghiệm 4 lựa chọn (A, B, C, D) trong thư mục DeTracNghiem/ABCD. Tự động tô màu xanh lá (#008000) cho đáp án đúng.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["fileName"] = new JsonObject { ["type"] = "string", ["description"] = "Tên file .docx (vd: De_Toan_ABCD.docx)" },
                        ["questions"] = new JsonObject
                        {
                            ["type"] = "array",
                            ["items"] = new JsonObject
                            {
                                ["type"] = "object",
                                ["properties"] = new JsonObject
                                {
                                    ["question"] = new JsonObject { ["type"] = "string" },
                                    ["optionA"] = new JsonObject { ["type"] = "string" },
                                    ["optionB"] = new JsonObject { ["type"] = "string" },
                                    ["optionC"] = new JsonObject { ["type"] = "string" },
                                    ["optionD"] = new JsonObject { ["type"] = "string" },
                                    ["correctOption"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("A", "B", "C", "D") }
                                },
                                ["required"] = new JsonArray("question", "optionA", "optionB", "optionC", "optionD", "correctOption")
                            }
                        }
                    },
                    ["required"] = new JsonArray("fileName", "questions")
                }),

            BuildTool("create_true_false_quiz_docx",
                "Tạo file .docx bộ câu hỏi Đúng / Sai (mỗi câu 4 ý a, b, c, d) trong thư mục DeTracNghiem/DungSai. Tự động tô màu xanh lá cho các ý isCorrect == true.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["fileName"] = new JsonObject { ["type"] = "string", ["description"] = "Tên file .docx (vd: De_Sinh_DungSai.docx)" },
                        ["questions"] = new JsonObject
                        {
                            ["type"] = "array",
                            ["items"] = new JsonObject
                            {
                                ["type"] = "object",
                                ["properties"] = new JsonObject
                                {
                                    ["question"] = new JsonObject { ["type"] = "string" },
                                    ["a"] = BuildTfStatementSchema(),
                                    ["b"] = BuildTfStatementSchema(),
                                    ["c"] = BuildTfStatementSchema(),
                                    ["d"] = BuildTfStatementSchema()
                                },
                                ["required"] = new JsonArray("question", "a", "b", "c", "d")
                            }
                        }
                    },
                    ["required"] = new JsonArray("fileName", "questions")
                }),

            BuildTool("create_short_answer_quiz_docx",
                "Tạo file .docx bộ câu hỏi Trả lời ngắn (đáp án là SỐ) trong thư mục DeTracNghiem/TraLoiNgan.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["fileName"] = new JsonObject { ["type"] = "string", ["description"] = "Tên file .docx (vd: De_Ly_TraLoiNgan.docx)" },
                        ["questions"] = new JsonObject
                        {
                            ["type"] = "array",
                            ["items"] = new JsonObject
                            {
                                ["type"] = "object",
                                ["properties"] = new JsonObject
                                {
                                    ["question"] = new JsonObject { ["type"] = "string" },
                                    ["answerNumber"] = new JsonObject { ["type"] = "string", ["description"] = "Đáp án số (vd: 24, -3.5, 12.25)" }
                                },
                                ["required"] = new JsonArray("question", "answerNumber")
                            }
                        }
                    },
                    ["required"] = new JsonArray("fileName", "questions")
                })
        };

        return new JsonObject { ["tools"] = tools };
    }

    private static JsonObject EmptySchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject()
    };

    private static JsonObject FileTargetSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["type"] = new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray("Abcd", "TrueFalse", "ShortAnswer"),
                ["description"] = "Loại đề trắc nghiệm"
            },
            ["fileName"] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "Tên file .docx (vd: Mau_TracNghiem_ABCD.docx)"
            }
        },
        ["required"] = new JsonArray("type", "fileName")
    };

    private static JsonObject BuildTfStatementSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["text"] = new JsonObject { ["type"] = "string" },
            ["isCorrect"] = new JsonObject { ["type"] = "boolean" }
        },
        ["required"] = new JsonArray("text", "isCorrect")
    };

    private static JsonObject BuildTool(string name, string description, JsonObject inputSchema) => new()
    {
        ["name"] = name,
        ["description"] = description,
        ["inputSchema"] = inputSchema
    };

    private static JsonObject HandleToolsCall(JsonObject? paramsObj)
    {
        string? name = paramsObj?["name"]?.GetValue<string>();
        var args = paramsObj?["arguments"]?.AsObject();

        try
        {
            string message = name switch
            {
                "get_app_info" => ExecuteGetAppInfo(),
                "get_app_status" => ExecuteGetAppStatus(),
                "list_games" => ExecuteListGames(),
                "get_game_info" => ExecuteGetGameInfo(args),
                "list_quiz_files" => ExecuteListQuizFiles(),
                "list_exam_files" => ExecuteListExamFiles(args),
                "get_exam" => ExecuteGetExam(args),
                "validate_exam" => ExecuteValidateExam(args),
                "get_exam_statistics" => ExecuteGetExamStatistics(args),
                "get_file_info" => ExecuteGetFileInfo(args),
                "get_data_status" => ExecuteGetDataStatus(),
                "get_available_features" => ExecuteGetAvailableFeatures(),
                "get_audio_status" => ExecuteGetAudioStatus(),
                "create_abcd_quiz_docx" => ExecuteCreateAbcd(args),
                "create_true_false_quiz_docx" => ExecuteCreateTrueFalse(args),
                "create_short_answer_quiz_docx" => ExecuteCreateShortAnswer(args),
                _ => throw new InvalidOperationException($"Unknown tool: {name}")
            };

            return new JsonObject
            {
                ["content"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = message
                    }
                }
            };
        }
        catch (Exception ex)
        {
            return new JsonObject
            {
                ["isError"] = true,
                ["content"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = $"Lỗi: {ex.Message}"
                    }
                }
            };
        }
    }

    private static string EnsureSafeDocxFileName(string? fileName, string defaultName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return defaultName;

        string trimmed = fileName.Trim();
        if (trimmed.Contains("..") || trimmed.Contains('/') || trimmed.Contains('\\') || Path.IsPathRooted(trimmed))
            throw new ArgumentException("Tên file không hợp lệ (không được chứa đường dẫn hoặc '..').");

        string clean = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(clean))
            throw new ArgumentException("Tên file không được để trống.");

        if (!clean.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
            clean += ".docx";

        return clean;
    }

    private static QuizQuestionType ParseQuestionType(JsonObject? args)
    {
        string raw = args?["type"]?.GetValue<string>()?.Trim()
            ?? throw new ArgumentException("Thiếu tham số 'type' (Abcd, TrueFalse, ShortAnswer).");

        return raw.ToLowerInvariant() switch
        {
            "abcd" => QuizQuestionType.Abcd,
            "truefalse" => QuizQuestionType.TrueFalse,
            "shortanswer" => QuizQuestionType.ShortAnswer,
            _ => throw new ArgumentException($"Loại đề không hợp lệ: {raw}")
        };
    }

    private static string ResolveSafeExistingExamPath(JsonObject? args, out QuizQuestionType qType)
    {
        qType = ParseQuestionType(args);
        string fileName = EnsureSafeDocxFileName(args?["fileName"]?.GetValue<string>(), "");
        string folder = qType switch
        {
            QuizQuestionType.Abcd => DocxQuizParserService.AbcdFolderPath,
            QuizQuestionType.TrueFalse => DocxQuizParserService.TrueFalseFolderPath,
            QuizQuestionType.ShortAnswer => DocxQuizParserService.ShortAnswerFolderPath,
            _ => throw new ArgumentException("Loại đề không hợp lệ.")
        };

        string fullPath = Path.GetFullPath(Path.Combine(folder, fileName));
        string folderFull = Path.GetFullPath(folder);
        if (!fullPath.StartsWith(folderFull, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Truy cập file ngoài thư mục cho phép bị từ chối.");

        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Không tìm thấy file đề: {fileName}");

        return fullPath;
    }

    private static List<QuizQuestion> ParseExamQuestions(string fullPath, QuizQuestionType qType)
    {
        return qType switch
        {
            QuizQuestionType.Abcd => DocxQuizParserService.ParseAbcdDocx(fullPath),
            QuizQuestionType.TrueFalse => DocxQuizParserService.ParseTrueFalseDocx(fullPath),
            QuizQuestionType.ShortAnswer => DocxQuizParserService.ParseShortAnswerDocx(fullPath),
            _ => new List<QuizQuestion>()
        };
    }

    private static string ExecuteGetAppInfo()
    {
        var info = new
        {
            name = "Mini Game Hub",
            version = UpdateService.CurrentVersion,
            baseDirectory = AppContext.BaseDirectory,
            quizFolder = DocxQuizParserService.QuizFolderPath,
            supportedModes = Enum.GetNames<GameMode>(),
            supportedThemes = Enum.GetNames<AppTheme>()
        };
        return JsonSerializer.Serialize(info, new JsonSerializerOptions(JsonOutOptions) { WriteIndented = true });
    }

    private static string ExecuteGetAppStatus()
    {
        int abcdCount = DocxQuizParserService.GetDocxFiles(QuizQuestionType.Abcd).Count;
        int tfCount = DocxQuizParserService.GetDocxFiles(QuizQuestionType.TrueFalse).Count;
        int saCount = DocxQuizParserService.GetDocxFiles(QuizQuestionType.ShortAnswer).Count;
        return $"App: Mini Game Hub v{UpdateService.CurrentVersion}\n" +
               $"Thư mục đề: {DocxQuizParserService.QuizFolderPath}\n" +
               $"Số file đề: ABCD={abcdCount}, DungSai={tfCount}, TraLoiNgan={saCount}\n" +
               $"Âm thanh: {(SoundService.IsMuted ? "Đang tắt tiếng" : "Đang bật")}";
    }

    private static string ExecuteListGames()
    {
        var games = Enum.GetValues<GameMode>().Select(m => new
        {
            id = m.ToString(),
            name = m switch
            {
                GameMode.Quiz => "Trắc nghiệm (Quiz)",
                GameMode.RandomPicker => "Quay random (RandomPicker)",
                GameMode.DuckRace => "Đua vịt 3D (DuckRace)",
                GameMode.Lottery => "Xổ số / Bốc thăm chữ (Lottery)",
                _ => m.ToString()
            }
        });
        return JsonSerializer.Serialize(games, new JsonSerializerOptions(JsonOutOptions) { WriteIndented = true });
    }

    private static string ExecuteGetGameInfo(JsonObject? args)
    {
        string raw = args?["gameMode"]?.GetValue<string>() ?? throw new ArgumentException("Thiếu gameMode");
        if (!Enum.TryParse<GameMode>(raw, true, out var mode))
            throw new ArgumentException($"GameMode không hợp lệ: {raw}");

        object info = mode switch
        {
            GameMode.Quiz => new { id = "Quiz", name = "Trắc nghiệm", formats = new[] { "ABCD", "TrueFalse", "ShortAnswer" }, source = "DeTracNghiem/*.docx" },
            GameMode.RandomPicker => new { id = "RandomPicker", name = "Quay random", presetsCount = StorageService.LoadPresets(GameMode.RandomPicker).Count },
            GameMode.DuckRace => new { id = "DuckRace", name = "Đua vịt 3D", presetsCount = StorageService.LoadPresets(GameMode.DuckRace).Count },
            GameMode.Lottery => new { id = "Lottery", name = "Xổ số / Bốc thăm chữ", presetsCount = StorageService.LoadPresets(GameMode.Lottery).Count },
            _ => new { id = mode.ToString() }
        };
        return JsonSerializer.Serialize(info, new JsonSerializerOptions(JsonOutOptions) { WriteIndented = true });
    }

    private static string ExecuteListQuizFiles()
    {
        var abcd = DocxQuizParserService.GetDocxFiles(QuizQuestionType.Abcd).Select(f => f.Name);
        var tf = DocxQuizParserService.GetDocxFiles(QuizQuestionType.TrueFalse).Select(f => f.Name);
        var sa = DocxQuizParserService.GetDocxFiles(QuizQuestionType.ShortAnswer).Select(f => f.Name);

        return $"ABCD: {string.Join(", ", abcd)}\nDungSai: {string.Join(", ", tf)}\nTraLoiNgan: {string.Join(", ", sa)}";
    }

    private static string ExecuteListExamFiles(JsonObject? args)
    {
        string? rawType = args?["type"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(rawType))
        {
            var qType = ParseQuestionType(args);
            var files = DocxQuizParserService.GetDocxFiles(qType).Select(f => new { f.Name, SizeBytes = f.Length, LastModified = f.LastWriteTimeUtc });
            return JsonSerializer.Serialize(files, new JsonSerializerOptions(JsonOutOptions) { WriteIndented = true });
        }

        var all = new
        {
            Abcd = DocxQuizParserService.GetDocxFiles(QuizQuestionType.Abcd).Select(f => f.Name),
            TrueFalse = DocxQuizParserService.GetDocxFiles(QuizQuestionType.TrueFalse).Select(f => f.Name),
            ShortAnswer = DocxQuizParserService.GetDocxFiles(QuizQuestionType.ShortAnswer).Select(f => f.Name)
        };
        return JsonSerializer.Serialize(all, new JsonSerializerOptions(JsonOutOptions) { WriteIndented = true });
    }

    private static string ExecuteGetExam(JsonObject? args)
    {
        string fullPath = ResolveSafeExistingExamPath(args, out var qType);
        var questions = ParseExamQuestions(fullPath, qType);
        var payload = new
        {
            fileName = Path.GetFileName(fullPath),
            type = qType.ToString(),
            totalQuestions = questions.Count,
            questions = questions.Select((q, i) => new
            {
                index = i + 1,
                question = q.QuestionText,
                options = qType == QuizQuestionType.Abcd ? q.Options : null,
                correctAnswer = q.CorrectLetter
            })
        };
        return JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonOutOptions) { WriteIndented = true });
    }

    private static string ExecuteValidateExam(JsonObject? args)
    {
        string fullPath = ResolveSafeExistingExamPath(args, out var qType);
        var questions = ParseExamQuestions(fullPath, qType);
        var issues = new List<string>();
        for (int i = 0; i < questions.Count; i++)
        {
            var q = questions[i];
            if (string.IsNullOrWhiteSpace(q.QuestionText))
                issues.Add($"Câu {i + 1}: Nội dung câu hỏi trống.");
            if (qType == QuizQuestionType.Abcd && q.Options.Any(string.IsNullOrWhiteSpace))
                issues.Add($"Câu {i + 1}: Thiếu đáp án A/B/C/D.");
            if (qType == QuizQuestionType.ShortAnswer && string.IsNullOrWhiteSpace(q.ShortAnswerText))
                issues.Add($"Câu {i + 1}: Thiếu đáp án số.");
        }

        var result = new
        {
            fileName = Path.GetFileName(fullPath),
            isValid = questions.Count > 0 && issues.Count == 0,
            totalQuestions = questions.Count,
            issues
        };
        return JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonOutOptions) { WriteIndented = true });
    }

    private static string ExecuteGetExamStatistics(JsonObject? args)
    {
        string fullPath = ResolveSafeExistingExamPath(args, out var qType);
        var questions = ParseExamQuestions(fullPath, qType);
        var stats = new
        {
            fileName = Path.GetFileName(fullPath),
            type = qType.ToString(),
            totalQuestions = questions.Count
        };
        return JsonSerializer.Serialize(stats, new JsonSerializerOptions(JsonOutOptions) { WriteIndented = true });
    }

    private static string ExecuteGetFileInfo(JsonObject? args)
    {
        string fullPath = ResolveSafeExistingExamPath(args, out _);
        var fi = new FileInfo(fullPath);
        var info = new
        {
            name = fi.Name,
            fullPath = fi.FullName,
            sizeBytes = fi.Length,
            lastWriteTimeUtc = fi.LastWriteTimeUtc
        };
        return JsonSerializer.Serialize(info, new JsonSerializerOptions(JsonOutOptions) { WriteIndented = true });
    }

    private static string ExecuteGetDataStatus()
    {
        var abcd = DocxQuizParserService.GetDocxFiles(QuizQuestionType.Abcd);
        var tf = DocxQuizParserService.GetDocxFiles(QuizQuestionType.TrueFalse);
        var sa = DocxQuizParserService.GetDocxFiles(QuizQuestionType.ShortAnswer);
        var presets = StorageService.LoadPresets();
        var data = new
        {
            quizFolder = DocxQuizParserService.QuizFolderPath,
            abcdFiles = abcd.Count,
            trueFalseFiles = tf.Count,
            shortAnswerFiles = sa.Count,
            totalSizeBytes = abcd.Concat(tf).Concat(sa).Sum(f => f.Length),
            savedPresetsCount = presets.Count
        };
        return JsonSerializer.Serialize(data, new JsonSerializerOptions(JsonOutOptions) { WriteIndented = true });
    }

    private static string ExecuteGetAvailableFeatures()
    {
        var features = new[]
        {
            "Quiz (ABCD, Đúng/Sai, Trả lời ngắn từ .docx)",
            "RandomPicker (Quay random)",
            "DuckRace (Đua vịt 3D)",
            "Lottery (Xổ số / Bốc thăm chữ)",
            "DOCX Quiz Parser & Generator",
            "Saved Presets Storage",
            "Sound Effects & Mute Toggle",
            "Themes (Default, Christmas)"
        };
        return JsonSerializer.Serialize(features, new JsonSerializerOptions(JsonOutOptions) { WriteIndented = true });
    }

    private static string ExecuteGetAudioStatus()
    {
        return JsonSerializer.Serialize(new { isMuted = SoundService.IsMuted }, JsonOutOptions);
    }

    private static string ExecuteCreateAbcd(JsonObject? args)
    {
        string fileName = EnsureSafeDocxFileName(args?["fileName"]?.GetValue<string>(), "Quiz_ABCD.docx");
        var questions = args?["questions"]?.AsArray() ?? throw new ArgumentException("Thiếu danh sách questions");
        Directory.CreateDirectory(DocxQuizParserService.AbcdFolderPath);
        string fullPath = Path.Combine(DocxQuizParserService.AbcdFolderPath, fileName);

        using var doc = WordprocessingDocument.Create(fullPath, WordprocessingDocumentType.Document);
        var mainPart = doc.AddMainDocumentPart();
        mainPart.Document = new Document(new Body());
        var body = mainPart.Document.Body!;

        int idx = 1;
        foreach (var qNode in questions)
        {
            var q = qNode!.AsObject();
            string qText = q["question"]!.GetValue<string>();
            string correct = q["correctOption"]!.GetValue<string>().Trim().ToUpperInvariant();

            AddPara(body, $"Câu {idx++}: {qText}", null, true);
            AddPara(body, $"A. {q["optionA"]!.GetValue<string>()}", correct == "A" ? "008000" : null, correct == "A");
            AddPara(body, $"B. {q["optionB"]!.GetValue<string>()}", correct == "B" ? "008000" : null, correct == "B");
            AddPara(body, $"C. {q["optionC"]!.GetValue<string>()}", correct == "C" ? "008000" : null, correct == "C");
            AddPara(body, $"D. {q["optionD"]!.GetValue<string>()}", correct == "D" ? "008000" : null, correct == "D");
            AddPara(body, "", null, false);
        }

        mainPart.Document.Save();
        return $"Đã tạo thành công {questions.Count} câu hỏi ABCD tại: {fullPath}";
    }

    private static string ExecuteCreateTrueFalse(JsonObject? args)
    {
        string fileName = EnsureSafeDocxFileName(args?["fileName"]?.GetValue<string>(), "Quiz_DungSai.docx");
        var questions = args?["questions"]?.AsArray() ?? throw new ArgumentException("Thiếu danh sách questions");
        Directory.CreateDirectory(DocxQuizParserService.TrueFalseFolderPath);
        string fullPath = Path.Combine(DocxQuizParserService.TrueFalseFolderPath, fileName);

        using var doc = WordprocessingDocument.Create(fullPath, WordprocessingDocumentType.Document);
        var mainPart = doc.AddMainDocumentPart();
        mainPart.Document = new Document(new Body());
        var body = mainPart.Document.Body!;

        int idx = 1;
        foreach (var qNode in questions)
        {
            var q = qNode!.AsObject();
            AddPara(body, $"Câu {idx++}: {q["question"]!.GetValue<string>()}", null, true);

            foreach (var key in new[] { "a", "b", "c", "d" })
            {
                var st = q[key]!.AsObject();
                string text = st["text"]!.GetValue<string>();
                bool isCorrect = st["isCorrect"]!.GetValue<bool>();
                AddPara(body, $"{key}. {text}", isCorrect ? "008000" : null, isCorrect);
            }
            AddPara(body, "", null, false);
        }

        mainPart.Document.Save();
        return $"Đã tạo thành công {questions.Count} câu hỏi Đúng/Sai tại: {fullPath}";
    }

    private static string ExecuteCreateShortAnswer(JsonObject? args)
    {
        string fileName = EnsureSafeDocxFileName(args?["fileName"]?.GetValue<string>(), "Quiz_TraLoiNgan.docx");
        var questions = args?["questions"]?.AsArray() ?? throw new ArgumentException("Thiếu danh sách questions");
        Directory.CreateDirectory(DocxQuizParserService.ShortAnswerFolderPath);
        string fullPath = Path.Combine(DocxQuizParserService.ShortAnswerFolderPath, fileName);

        using var doc = WordprocessingDocument.Create(fullPath, WordprocessingDocumentType.Document);
        var mainPart = doc.AddMainDocumentPart();
        mainPart.Document = new Document(new Body());
        var body = mainPart.Document.Body!;

        int idx = 1;
        foreach (var qNode in questions)
        {
            var q = qNode!.AsObject();
            AddPara(body, $"Câu {idx++}: {q["question"]!.GetValue<string>()}", null, true);
            AddPara(body, $"Đáp án: {q["answerNumber"]!.ToString()}", "008000", true);
            AddPara(body, "", null, false);
        }

        mainPart.Document.Save();
        return $"Đã tạo thành công {questions.Count} câu hỏi Trả lời ngắn tại: {fullPath}";
    }

    private static void AddPara(Body body, string text, string? hexColor, bool bold)
    {
        var rPr = new RunProperties();
        if (bold) rPr.Append(new Bold());
        if (!string.IsNullOrEmpty(hexColor)) rPr.Append(new Color { Val = hexColor });
        body.Append(new Paragraph(new Run(rPr, new Text(text) { Space = SpaceProcessingModeValues.Preserve })));
    }
}
