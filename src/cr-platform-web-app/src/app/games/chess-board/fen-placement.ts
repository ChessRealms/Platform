const pieceCodes = ['P', 'N', 'B', 'R', 'Q', 'K', 'p', 'n', 'b', 'r', 'q', 'k'] as const;
const pieces = new Set<string>(pieceCodes);

export type PieceCode = (typeof pieceCodes)[number];
export type BoardCell = PieceCode | null;

/** Reads only the placement field. Game metadata in the rest of the FEN belongs to its caller. */
export function parseFenPlacement(fen: string): readonly BoardCell[] | null {
  const ranks = fen.trim().split(/\s+/, 1)[0].split('/');
  if (ranks.length !== 8) {
    return null;
  }

  const cells: BoardCell[] = [];
  for (const rank of ranks) {
    if (/[1-8]{2}/.test(rank)) {
      return null;
    }

    const start = cells.length;
    for (const token of rank) {
      if (pieces.has(token)) {
        cells.push(token as PieceCode);
      } else if (/^[1-8]$/.test(token)) {
        cells.push(...Array<BoardCell>(Number(token)).fill(null));
      } else {
        return null;
      }
    }
    if (cells.length - start !== 8) {
      return null;
    }
  }
  return Object.freeze(cells);
}
