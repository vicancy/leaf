using System.Text.Json;

namespace Leaf.Core;

public sealed record PageBookmark(int Page,string Title,string Note);

public sealed partial class Catalog
{
    // Personal reading metadata stays with the stable catalog ID, outside the PDF.
    public List<PageBookmark> ReadBookmarks(string id)
    {
        lock(_gate)
        {
            Get(id);
            return ValidateBookmarks(JsonSerializer.Deserialize<List<PageBookmark>>(Setting("bookmarks:"+id)??"[]")??throw new InvalidDataException("The bookmark list is invalid."));
        }
    }
    public void SaveBookmarks(string id,List<PageBookmark> bookmarks)
    {
        var validated=ValidateBookmarks(bookmarks);
        lock(_gate){Get(id);SetSetting("bookmarks:"+id,JsonSerializer.Serialize(validated));}
    }
    static List<PageBookmark> ValidateBookmarks(List<PageBookmark> bookmarks)
    {
        if(bookmarks.Count>10000)throw new ArgumentException("Too many bookmarks.");
        var pages=new HashSet<int>();
        return bookmarks.Select(bookmark=>
        {
            if(bookmark is null||bookmark.Page<1||!pages.Add(bookmark.Page))throw new ArgumentException("Each bookmark needs a unique page number.");
            if(bookmark.Title is null||bookmark.Note is null||bookmark.Title.Length>200||bookmark.Note.Length>8000)throw new ArgumentException("The bookmark name or note is too long.");
            return bookmark with{Title=string.IsNullOrWhiteSpace(bookmark.Title)?$"Page {bookmark.Page}":bookmark.Title.Trim(),Note=bookmark.Note.Trim()};
        }).OrderBy(bookmark=>bookmark.Page).ToList();
    }
}
