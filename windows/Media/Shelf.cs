namespace SimpleVideoEditor.Media;

/// <summary>Keeps pictures in memory for as long as there is room, and drops the ones nobody has asked for the longest.</summary>
internal sealed class Shelf(long room)
{
    private readonly Dictionary<PictureRequest, LinkedListNode<(PictureRequest Request, Picture Picture)>> places = [];
    private readonly LinkedList<(PictureRequest Request, Picture Picture)> order = [];      // the latest first
    private long used;

    public Picture? Find(PictureRequest request)
    {
        lock (order)
        {
            if (!places.TryGetValue(request, out var place)) return null;
            order.Remove(place);
            order.AddFirst(place);
            return place.Value.Picture;
        }
    }

    public void Keep(PictureRequest request, Picture picture)
    {
        lock (order)
        {
            if (places.ContainsKey(request)) return;
            places[request] = order.AddFirst((request, picture));
            for (used += picture.Pixels.Length; used > room && order.Last is { } last; order.RemoveLast())
            {
                used -= last.Value.Picture.Pixels.Length;
                places.Remove(last.Value.Request);
            }
        }
    }
}
