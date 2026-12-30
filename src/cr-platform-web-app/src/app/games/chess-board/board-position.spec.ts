import { signal } from '@angular/core';
import { BoardPosition, squareIndex, squareNames } from './board-position';

describe('BoardPosition', () => {
  const emptyPlacement = '8/8/8/8/8/8/8/8';
  const startFen = 'rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1';

  it('has 64 cells in rank order from a8 to h1, with reversible coordinates', () => {
    const board = new BoardPosition();
    expect(board.cells()).toEqual(Array(64).fill(null));
    expect(squareNames.slice(0, 9)).toEqual(['a8', 'b8', 'c8', 'd8', 'e8', 'f8', 'g8', 'h8', 'a7']);
    expect(squareNames[63]).toBe('h1');
    expect(squareNames.map(squareIndex)).toEqual(Array.from({ length: 64 }, (_, index) => index));
  });

  it('places, replaces, and clears pieces using coordinates or indices', () => {
    const board = new BoardPosition();
    expect(board.setPiece('b8', 'N')).toBe(true);
    expect(board.getPiece(1)).toBe('N');
    expect(board.setPiece(1, 'q')).toBe(true);
    expect(board.getPiece('b8')).toBe('q');
    expect(board.setPiece('b8', null)).toBe(true);
    expect(board.getPiece(1)).toBeNull();
  });

  it.each([-1, 64, 3.5, NaN, 'a0', 'a10', 'i8'])('rejects out-of-range square %s', square => {
    const board = new BoardPosition();
    const before = board.cells();
    expect(board.getPiece(square)).toBeUndefined();
    expect(board.setPiece(square, 'P')).toBe(false);
    expect(board.cells()).toBe(before);
  });

  it('imports a full FEN or a placement on its own', () => {
    const board = new BoardPosition();
    expect(board.importFen(startFen)).toBe(true);
    expect(board.getPiece('a8')).toBe('r');
    expect(board.getPiece('e1')).toBe('K');
    expect(board.getPiece('e4')).toBeNull();
    expect(board.importFen(emptyPlacement)).toBe(true);
    expect(board.cells()).toEqual(Array(64).fill(null));
  });

  it.each([
    '',
    '8/8/8/8/8/8/8',
    '8/8/8/8/8/8/8/8/8',
    '8/8/8/8/8/8/8/7',
    '8/8/8/8/8/8/8/8P',
    '8/8/8/8/8/8/8/9',
    '8/8/8/8/8/8/8/7x',
    '8/8/8/8/8/8/8/44',
  ])('preserves the complete position on malformed placement %j', fen => {
    const board = new BoardPosition();
    board.importFen(startFen);
    const before = board.cells();
    expect(board.importFen(fen)).toBe(false);
    expect(board.cells()).toBe(before);
  });

  it('applies edits after loading a FEN and accepts a later valid FEN', () => {
    const fen = signal(startFen);
    const board = new BoardPosition(fen);
    expect(board.makeMove('e2', 'e4')).toBe(true);
    const afterMove = board.cells();
    fen.set('bad FEN');
    expect(board.cells()).toBe(afterMove);
    fen.set(emptyPlacement);
    expect(board.getPiece('e4')).toBeNull();
  });

  it('applies dependent moves in order and publishes only the final cells', () => {
    const board = new BoardPosition();
    board.importFen(startFen);
    const before = board.cells();
    expect(board.applyBatch(() => {
      expect(board.makeMove('e2', 'e4')).toBe(true);
      expect(board.makeMove('d7', 'd5')).toBe(true);
      expect(board.getPiece('d5')).toBe('p');
      expect(board.cells()).toBe(before);
      return board.makeMove('e4', 'd5');
    })).toBe(true);
    expect(board.getPiece('d5')).toBe('P');
    expect(board.getPiece('e4')).toBeNull();
    expect(board.cells()).not.toBe(before);
    expect(Object.isFrozen(board.cells())).toBe(true);
  });

  it('discards a failed draft and accepts the next batch', () => {
    const board = new BoardPosition();
    board.importFen(startFen);
    const before = board.cells();
    expect(() => board.applyBatch(() => {
      board.makeMove('e2', 'e4');
      throw new Error('Interrupted batch');
    })).toThrow('Interrupted batch');
    expect(board.cells()).toBe(before);
    expect(board.applyBatch(() => board.makeMove('e2', 'e3'))).toBe(true);
    expect(board.getPiece('e4')).toBeNull();
    expect(board.getPiece('e3')).toBe('P');
  });

  it('clears the origin and replaces the destination on a confirmed capture', () => {
    const board = new BoardPosition();
    board.importFen('8/8/8/3p4/4P3/8/8/8');
    const before = board.cells();
    expect(board.makeMove('e4', 'd5')).toBe(true);
    expect(board.getPiece('e4')).toBeNull();
    expect(board.getPiece('d5')).toBe('P');
    expect(before[squareIndex('d5')!]).toBe('p');
    const after = board.cells();
    expect(board.makeMove('d5', 'd5')).toBe(false);
    expect(board.makeMove('e4', 'd5')).toBe(false);
    expect(board.cells()).toBe(after);
  });

  it.each([
    ['e1', 'g1', 'h1', 'f1', 'K', 'R'],
    ['e1', 'c1', 'a1', 'd1', 'K', 'R'],
    ['e8', 'g8', 'h8', 'f8', 'k', 'r'],
    ['e8', 'c8', 'a8', 'd8', 'k', 'r'],
  ])('moves both pieces for standard castling %s–%s', (from, to, rookFrom, rookTo, king, rook) => {
    const board = new BoardPosition();
    board.importFen('r3k2r/8/8/8/8/8/8/R3K2R');
    expect(board.makeCastling(from, to)).toBe(true);
    expect(board.getPiece(from)).toBeNull();
    expect(board.getPiece(rookFrom)).toBeNull();
    expect(board.getPiece(to)).toBe(king);
    expect(board.getPiece(rookTo)).toBe(rook);
  });

  it.each([['e1', 'f1'], ['e1', 'b1'], ['e2', 'g2'], ['e8', 'b8']])(
    'rejects an invalid castling path %s–%s without moving either piece', (from, to) => {
      const board = new BoardPosition();
      board.importFen(from === 'e2' ? '4k3/8/8/8/8/8/4K2R/8' : 'r3k2r/8/8/8/8/8/8/R3K2R');
      const before = board.cells();
      expect(board.makeCastling(from, to)).toBe(false);
      expect(board.cells()).toBe(before);
    },
  );

  it('keeps both pieces in place if castling cannot be drawn from the current cells', () => {
    const board = new BoardPosition();
    board.importFen('8/8/8/8/8/8/8/4KN2');
    const before = board.cells();
    expect(board.makeCastling('e1', 'g1')).toBe(false);
    expect(board.cells()).toBe(before);
    board.setPiece('h1', 'R');
    const occupied = board.cells();
    expect(board.makeCastling('e1', 'g1')).toBe(false);
    expect(board.cells()).toBe(occupied);
  });

  it.each([
    ['8/8/8/3pP3/8/8/8/8', 'e5', 'd6', 'd5', 'P'],
    ['8/8/8/8/4Pp2/8/8/8', 'f4', 'e3', 'e4', 'p'],
  ])('moves the pawn and clears the captured square for en passant from %s', (fen, from, to, captured, pawn) => {
    const board = new BoardPosition();
    board.importFen(fen);
    expect(board.makeEnPassant(from, to)).toBe(true);
    expect(board.getPiece(from)).toBeNull();
    expect(board.getPiece(captured)).toBeNull();
    expect(board.getPiece(to)).toBe(pawn);
  });

  it('keeps the position if an en passant move has no opposing pawn to clear', () => {
    const board = new BoardPosition();
    board.importFen('8/8/8/3PP3/8/8/8/8');
    const before = board.cells();
    expect(board.makeEnPassant('e5', 'd6')).toBe(false);
    expect(board.makeEnPassant('e5', 'e6')).toBe(false);
    expect(board.cells()).toBe(before);
  });
});
