# Incremental live game updates

**Status — Accepted**

[Live play today](../games.md#realtime-synchronization) fetches the entire move
history whenever the game revision changes. The incremental board response
carries missing moves and the current game state. A complete snapshot establishes
the board and restores it when a client cannot continue from its local position.

This contract supports [#80](https://github.com/ChessRealms/Platform/issues/80).
The [64-square board model](https://github.com/ChessRealms/Platform/issues/81)
applies the frames. See [#85](https://github.com/ChessRealms/Platform/issues/85)
for the API implementation and [#86](https://github.com/ChessRealms/Platform/issues/86)
for the web integration.

## HTTP and SignalR

SignalR sends `GameChanged(gameId, revision)` to notify the subscribed clients.
The opponent reads the board after a newer notification. The mover reads it
after the move request completes, including when the outcome of that request
is uncertain. A client also reads after subscribing or reconnecting. Each read
uses the last board that client successfully applied.

Clients opt in to the Protobuf representation of
`GET /api/games/{id}/board` with `Accept: application/protobuf`. A `200`
response carries the binary `BoardResponse` from
[`live_game_board_v1.proto`](live_game_board_v1.proto) with
`Content-Type: application/protobuf` and `X-Content-Type-Options: nosniff`.
Use `Vary: Accept` for negotiation on the shared route. HTTP/1.1 and HTTP/2 can
both carry this response.

Clients using the existing [JSON board representation](../games.md#http-contract)
continue to follow its contract. Move submission remains
`POST /api/games/{id}/moves` with the coordinate move and expected revision.
Board reads still require the caller to be a participant and return `404`
when the game is unavailable to that caller.

### Cursors and recovery

- `afterRevision` is the last game revision the client applied. It can advance
  for a move, draw offer, result, or another game-state change.
- `afterPly` is the number of individual moves in the client's applied history.
  It starts at zero at the recorded initial position, including positions that
  start with Black to move or with a fullmove number above one.

Send both query parameters for an incremental read. Omit both for a full
snapshot. Each cursor is a nonnegative decimal integer within JavaScript's
safe-integer range. A malformed cursor or a request with just one cursor
returns `400` for the Protobuf representation.

| Request relative to the server's current board | Response |
| --- | --- |
| Both cursors match | `204` with an empty body |
| The revision has advanced and the server can supply the suffix after `afterPly` | `200` with `basePly` equal to `afterPly` and the missing frames |
| The revision has advanced, and `afterPly` already matches | `200` with the current state and an empty frame list |
| A cursor is ahead of the server, the revision matches but the ply differs, or the requested suffix is unavailable | `200` with a full snapshot |
| Both cursors are omitted | `200` with a full snapshot |

## Apply a response

`revision`, `ply`, `state`, and either the frames or the snapshot describe
the same committed game version. `state` describes the position after the
last frame. It includes status, side to move, result, draw and rematch state,
deadlines, and clocks. The server sends `legalMoves` and `drawClaims` for the
caller if they have the turn in an active game. Both lists are empty otherwise.
`serverTime` is the response's time reference for clocks and deadlines.
Timestamps use ISO 8601 with an offset. A game without a time control has
no `clock` field.

For an incremental response, the first frame is the move at `basePly + 1`.
The server returns the frames in order and
`frames.length == ply - basePly`. When the client receives a newer revision
for the current game, it checks the base against its applied ply, stages the
board changes in order, appends the SAN entries once, and publishes the board,
history, state, and cursors together. An empty batch applies only the state and
revision. A response from a superseded request or for a revision the client
has already applied can be discarded. If the base, frame count, or a frame
cannot be applied, discard the batch and read again without cursors. This
includes frames with an unknown move kind.

Presence of `snapshot` selects a full response. It has `basePly = 0` and an
empty top-level `frames` list. It carries the game ID, both seats, the current
FEN and all `ply` history entries, including their move numbers and colors.
Use the FEN to replace the board and install the history and state together.
A recovery snapshot can replace a local board at the same revision.
Seat IDs and display information come from this snapshot. For a guest,
`displayName` is the guest name.

### Move frames

Each frame contains a lowercase coordinate move, SAN, and a `MoveKind`.
Ordinary moves and captures share kind `0`. Move the piece from the source
square and replace the destination. A promotion carries the resulting piece
in the coordinate suffix, for example `a7a8q`. The suffix values are `q`,
`r`, `b`, and `n`. Clear the source and place the promoted piece together.

| Kind | Example move | Placement change |
| --- | --- | --- |
| `0` standard | `e2e4`, `e4d5`, `a7a8q` | Clear the source and set the destination |
| `1` castling | `e1g1` | Move the king from `e1` to `g1` and the rook from `h1` to `f1` together. Derive the rook squares from the king's rank and side. |
| `2` en passant | `e5d6` | Move the pawn and clear `d5`, the square on the source rank and destination file |

Draw offers and draw claims update the game state without adding a move frame.
For the move list, seed the next mover and fullmove number from the active
color and fullmove fields of the snapshot FEN. Alternate the mover after each
frame and advance the fullmove number after a Black move.

The board maps algebraic squares to zero-based indices from `a8 = 0` through
`h8 = 7`, `a7 = 8`, and `h1 = 63`. Viewer orientation only affects
rendering. Locally, a cell contains a FEN piece symbol or an empty value.
White pieces use `PNBRQK` and Black pieces use `pnbrqk`. The wire frame uses
coordinate strings and does not carry a board cell array.

## Examples

All requests target the same game and send `Accept: application/protobuf`.
The examples show decoded fields in Protobuf text format. Absent optional
fields are unset and omitted repeated fields are empty. The game starts at
revision 1 with zero plies after accepting a direct invitation.

### One new move

Black reads after White plays `1. e4`. Black is now on turn.

```http
GET /api/games/11111111-1111-4111-8111-111111111111/board?afterRevision=1&afterPly=0
Accept: application/protobuf
```

```textproto
revision: 2
base_ply: 0
ply: 1
frames { move: "e2e4" san: "e4" kind: MOVE_KIND_STANDARD }
state {
  status: "Active"
  side_to_move: "Black"
  invitation_expires_at: "2026-12-07T09:05:00+00:00"
  clock {
    time_control: "Blitz5"
    white_milliseconds: 297000
    black_milliseconds: 300000
    turn_deadline: "2026-12-07T09:05:04+00:00"
  }
  server_time: "2026-12-07T09:00:04.04+00:00"
  legal_moves: [
    "a7a6", "b7b6", "c7c6", "d7d6", "e7e6", "f7f6", "g7g6", "h7h6",
    "a7a5", "b7b5", "c7c5", "d7d5", "e7e5", "f7f5", "g7g5", "h7h5",
    "b8a6", "b8c6", "g8f6", "g8h6"
  ]
}
```

### Two missed moves

White reconnects with one applied ply after `1... e5` and `2. Nf3` have
committed. White is waiting for Black's move.

```http
GET /api/games/11111111-1111-4111-8111-111111111111/board?afterRevision=2&afterPly=1
Accept: application/protobuf
```

```textproto
revision: 4
base_ply: 1
ply: 3
frames { move: "e7e5" san: "e5" }
frames { move: "g1f3" san: "Nf3" }
state {
  status: "Active"
  side_to_move: "Black"
  invitation_expires_at: "2026-12-07T09:05:00+00:00"
  clock {
    time_control: "Blitz5"
    white_milliseconds: 295000
    black_milliseconds: 298000
    turn_deadline: "2026-12-07T09:05:06+00:00"
  }
  server_time: "2026-12-07T09:00:08.04+00:00"
}
```

### Draw offer without a move

White offers a draw. The revision advances and the ply stays at three.

```http
GET /api/games/11111111-1111-4111-8111-111111111111/board?afterRevision=4&afterPly=3
Accept: application/protobuf
```

```textproto
revision: 5
base_ply: 3
ply: 3
state {
  status: "Active"
  side_to_move: "Black"
  draw_offered_by: "White"
  invitation_expires_at: "2026-12-07T09:05:00+00:00"
  clock {
    time_control: "Blitz5"
    white_milliseconds: 295000
    black_milliseconds: 298000
    turn_deadline: "2026-12-07T09:05:06+00:00"
  }
  server_time: "2026-12-07T09:00:09.04+00:00"
}
```

### Full snapshot recovery

White discards an unusable batch and fetches the board without cursors.

```http
GET /api/games/11111111-1111-4111-8111-111111111111/board
Accept: application/protobuf
```

```textproto
revision: 5
ply: 3
state {
  status: "Active"
  side_to_move: "Black"
  draw_offered_by: "White"
  invitation_expires_at: "2026-12-07T09:05:00+00:00"
  clock {
    time_control: "Blitz5"
    white_milliseconds: 295000
    black_milliseconds: 298000
    turn_deadline: "2026-12-07T09:05:06+00:00"
  }
  server_time: "2026-12-07T09:00:10.04+00:00"
}
snapshot {
  game_id: "11111111-1111-4111-8111-111111111111"
  fen: "rnbqkbnr/pppp1ppp/8/4p3/4P3/5N2/PPPP1PPP/RNBQKB1R b KQkq - 1 2"
  white_player { id: "22222222-2222-4222-8222-222222222222" display_name: "white" }
  black_player { id: "33333333-3333-4333-8333-333333333333" display_name: "black" }
  history { move: "e2e4" san: "e4" move_number: "1" color: "White" }
  history { move: "e7e5" san: "e5" move_number: "1" color: "Black" }
  history { move: "g1f3" san: "Nf3" move_number: "2" color: "White" }
}
```

## Encoding comparison

The sample position is after `10... h6` at ply 20. In both cases the caller
is waiting. The first column models a client missing the last move and the
second a client missing all 20. Values are raw body bytes / gzip level 6 bytes
for the same state and moves, with HTTP headers excluded.

| Representation | 1 missing move | 20 missing moves |
| --- | ---: | ---: |
| Current JSON full board | 1970 / 690 | 1970 / 690 |
| JSON state with positional move frames | 490 / 309 | 809 / 445 |
| JSON with positional arrays throughout | 195 / 133 | 514 / 264 |
| MessagePack with positional arrays throughout | 136 / 122 | 344 / 270 |
| Protobuf with repeated move frames | 147 / 128 | 393 / 279 |

Protobuf keeps names and types in the schema and identifies fields by number on
the wire. Its compressed size is close to the positional MessagePack version
for these samples. Use new field numbers for additive changes and reserve
removed numbers and names. The Protobuf samples keep ISO timestamps and double
clock values and use the v1 field numbers above.
