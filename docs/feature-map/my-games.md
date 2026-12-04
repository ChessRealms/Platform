# My games

| Capability | Backend | Web |
| --- | --- | --- |
| Find an invitation or game | Returns only the signed-in account's entries. The list includes sent and received direct invitations and the host's private links. | Four filters cover **Invitations**, **Active**, **Finished** and **Closed invitations**. Active rows show whose turn it is. Finished rows show the player's result. |
| Browse older entries | Returns up to 20 rows per page and a cursor for the next page. | **Load more** extends the current list. **Refresh** starts again at the first page. |
| Follow live updates | SignalR announces list changes and HTTP supplies the current page data. | The selected filter refreshes. New rows appear while previously loaded rows that still qualify stay visible. Switching accounts discards the old list. |

## Questions for review

- While **Active** or **Finished** is open, can a player tell that a new
  invitation arrived? The current page refreshes the selected list. Use the UI
  recording to decide whether **Invitations** needs an indicator.
- Can a player find a particular older game with the existing filters and
  **Load more**? Record the point of friction before choosing new controls.
- How long does the first **Active** or **Finished** page take after a long
  absence? Its request settles all of that player's overdue active games in
  sequence before reading the page. Compare requests with zero and many
  overdue games before deciding whether to add a background worker.

See [My games in the web app](../games.md#play-from-the-web-app) and
[realtime synchronization](../games.md#realtime-synchronization).
