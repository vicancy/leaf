using System.Runtime.InteropServices;

namespace Leaf.Core;

internal static class PdfNative
{
    const string Dll = "pdfium";
    [StructLayout(LayoutKind.Sequential)] internal struct Point { public float X,Y; public Point(float x,float y){X=x;Y=y;} }
    [StructLayout(LayoutKind.Sequential)] internal struct Rect { public float Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)] internal struct Size {public float Width,Height;}
    [StructLayout(LayoutKind.Sequential)] internal struct Quad { public float X1,Y1,X2,Y2,X3,Y3,X4,Y4; }
    [StructLayout(LayoutKind.Sequential)] internal struct Writer { public int Version; public IntPtr WriteBlock; }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int WriteCallback(IntPtr self,IntPtr bytes,uint length);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern void FPDF_InitLibrary();
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern IntPtr FPDF_LoadMemDocument64(IntPtr data,nuint size,[MarshalAs(UnmanagedType.LPUTF8Str)] string? password);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern void FPDF_CloseDocument(IntPtr doc);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern uint FPDF_GetLastError();
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDF_GetPageCount(IntPtr doc);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDF_GetPageSizeByIndexF(IntPtr doc,int index,out Size size);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDF_GetSignatureCount(IntPtr doc);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern IntPtr FPDF_LoadPage(IntPtr doc,int index);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern void FPDF_ClosePage(IntPtr page);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern float FPDF_GetPageWidthF(IntPtr page);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern float FPDF_GetPageHeightF(IntPtr page);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern IntPtr FPDFBitmap_CreateEx(int width,int height,int format,IntPtr buffer,int stride);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern void FPDFBitmap_Destroy(IntPtr bitmap);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDFBitmap_FillRect(IntPtr bitmap,int left,int top,int width,int height,uint color);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern void FPDF_RenderPageBitmap(IntPtr bitmap,IntPtr page,int startX,int startY,int width,int height,int rotate,int flags);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDF_DeviceToPage(IntPtr page,int startX,int startY,int width,int height,int rotate,int deviceX,int deviceY,out double pageX,out double pageY);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDF_PageToDevice(IntPtr page,int startX,int startY,int width,int height,int rotate,double pageX,double pageY,out int x,out int y);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern IntPtr FPDFText_LoadPage(IntPtr page);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern void FPDFText_ClosePage(IntPtr text);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDFText_CountChars(IntPtr text);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern uint FPDFText_GetUnicode(IntPtr text,int index);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDFText_GetCharBox(IntPtr text,int index,out double left,out double right,out double bottom,out double top);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern IntPtr FPDFPage_CreateAnnot(IntPtr page,int subtype);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDFPage_GetAnnotCount(IntPtr page);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern IntPtr FPDFPage_GetAnnot(IntPtr page,int index);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDFPage_RemoveAnnot(IntPtr page,int index);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern void FPDFPage_CloseAnnot(IntPtr annot);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDFAnnot_GetSubtype(IntPtr annot);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDFAnnot_SetRect(IntPtr annot,ref Rect rect);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDFAnnot_GetRect(IntPtr annot,out Rect rect);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDFAnnot_SetColor(IntPtr annot,int type,uint r,uint g,uint b,uint a);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDFAnnot_GetColor(IntPtr annot,int type,out uint r,out uint g,out uint b,out uint a);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDFAnnot_AppendAttachmentPoints(IntPtr annot,ref Quad quad);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern nuint FPDFAnnot_CountAttachmentPoints(IntPtr annot);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDFAnnot_GetAttachmentPoints(IntPtr annot,nuint index,out Quad quad);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern nuint FPDFAnnot_GetInkListCount(IntPtr annot);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern nuint FPDFAnnot_GetInkListPath(IntPtr annot,nuint pathIndex,[Out] Point[]? buffer,nuint length);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDFAnnot_AddInkStroke(IntPtr annot,[In]Point[] points,nuint count);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDFAnnot_SetStringValue(IntPtr annot,[MarshalAs(UnmanagedType.LPUTF8Str)]string key,[MarshalAs(UnmanagedType.LPWStr)]string value);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern uint FPDFAnnot_GetStringValue(IntPtr annot,[MarshalAs(UnmanagedType.LPUTF8Str)]string key,IntPtr buffer,uint length);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDFAnnot_SetFlags(IntPtr annot,int flags);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDFAnnot_SetBorder(IntPtr annot,float horizontal,float vertical,float width);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDFAnnot_GetBorder(IntPtr annot,out float horizontal,out float vertical,out float width);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDF_SaveAsCopy(IntPtr doc,ref Writer writer,uint flags);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern nuint FPDF_GetDocPermissions(IntPtr doc);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDF_GetSecurityHandlerRevision(IntPtr doc);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern IntPtr FPDFBookmark_GetFirstChild(IntPtr doc,IntPtr bookmark);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern IntPtr FPDFBookmark_GetNextSibling(IntPtr doc,IntPtr bookmark);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern uint FPDFBookmark_GetTitle(IntPtr bookmark,IntPtr buffer,uint length);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern IntPtr FPDFBookmark_GetDest(IntPtr doc,IntPtr bookmark);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)] internal static extern int FPDFDest_GetDestPageIndex(IntPtr doc,IntPtr dest);
}
