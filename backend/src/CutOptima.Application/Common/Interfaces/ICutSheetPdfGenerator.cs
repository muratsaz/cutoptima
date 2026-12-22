using CutOptima.Domain.Entities;

namespace CutOptima.Application.Common.Interfaces;

public interface ICutSheetPdfGenerator
{
    byte[] GenerateCutSheetPdf(CuttingJob job);
}
