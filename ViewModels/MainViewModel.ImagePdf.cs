using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using VTMediaConvert.Services;

namespace VTMediaConvert.ViewModels;

/// <summary>"Combine into PDF" on the Images tab.</summary>
public partial class MainViewModel
{
    [ObservableProperty] private PdfPageSize _selectedPdfPageSize = PdfPageSize.FitImage;

    public IReadOnlyList<Choice<PdfPageSize>> PdfPageSizeChoices { get; } =
    [
        new(PdfPageSize.FitImage, "Trang vừa ảnh"),
        new(PdfPageSize.A4, "Trang A4")
    ];

    [RelayCommand]
    public async Task CreateImagePdf()
    {
        if (IsImageConverting || IsImageImporting) return;
        if (ImageFiles.Count == 0)
        {
            _dialogs.Info("Hãy thêm ảnh vào danh sách trước.", "Gộp thành PDF");
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Lưu PDF",
            Filter = "Tệp PDF (*.pdf)|*.pdf",
            FileName = Path.GetFileNameWithoutExtension(ImageFiles[0].FileName) + ".pdf",
            InitialDirectory = Directory.Exists(OutputDirectory) ? OutputDirectory : string.Empty,
            OverwritePrompt = false // an existing file is kept; the new one gets a number
        };
        if (dialog.ShowDialog() != true) return;
        await CreateImagePdfAsync(dialog.FileName);
    }

    internal async Task CreateImagePdfAsync(string outputPath)
    {
        var images = ImageFiles.Select(item => item.FilePath).ToList();
        var pageSize = SelectedPdfPageSize;
        _imageOperationCts?.Dispose();
        _imageOperationCts = new CancellationTokenSource();
        var token = _imageOperationCts.Token;
        IsImageConverting = true;
        ImageOverallProgress = 0;
        ImageStatusText = $"Đang gộp {images.Count} ảnh thành PDF…";
        bool failed = false;
        try
        {
            var progress = new Progress<double>(value => ImageOverallProgress = value);
            string written = await Task.Run(() => new ImagePdfService().CreateAsync(images, outputPath, pageSize, token, progress), token);
            ImageOverallProgress = 100;
            ImageStatusText = $"Đã tạo {Path.GetFileName(written)} ({images.Count} trang).";
        }
        catch (OperationCanceledException)
        {
            ImageStatusText = "Đã dừng tạo PDF.";
        }
        catch (Exception ex)
        {
            failed = true;
            AppLogService.Write("ImagePdf", "Không tạo được PDF.", ex);
            ImageStatusText = "Không tạo được PDF.";
            _dialogs.Warning(ex.GetBaseException().Message, "Gộp thành PDF");
        }
        finally
        {
            IsImageConverting = false;
            HasUnseenFailure |= failed;
        }
    }
}
