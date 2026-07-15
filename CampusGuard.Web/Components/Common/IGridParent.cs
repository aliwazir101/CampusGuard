namespace CampusGuard.Web.Components.Common;

public interface IGridParent<TItem>
{
    void AddColumn(GridColumn<TItem> column);
}
