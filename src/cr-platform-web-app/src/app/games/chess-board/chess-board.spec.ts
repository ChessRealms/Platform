import { TestBed } from '@angular/core/testing';
import { Subject } from 'rxjs';
import { vi } from 'vitest';
import { LiveMove } from '../game.models';
import { BoardPosition } from './board-position';
import { ChessBoard } from './chess-board';

describe('ChessBoard', () => {
  afterEach(() => vi.unstubAllGlobals());

  function liveBoard() {
    const fixture = TestBed.createComponent(ChessBoard);
    const moves = new Subject<LiveMove>();
    const position = new BoardPosition();
    position.importFen('7k/4p3/8/8/8/8/4P3/7K');
    fixture.componentRef.setInput('position', position);
    fixture.componentRef.setInput('color', 'White');
    fixture.componentRef.setInput('targets', new Set<string>());
    fixture.componentRef.setInput('liveMoves', moves);
    fixture.detectChanges();
    const root: HTMLElement = fixture.nativeElement;
    const audio = root.querySelector('audio')!;
    const play = vi.spyOn(audio, 'play').mockResolvedValue(undefined);
    const pause = vi.spyOn(audio, 'pause').mockImplementation(() => {});
    const animate = root.querySelector<HTMLButtonElement>('.animation-toggle')!;
    const confirm = (move: string) => {
      expect(position.makeMove(move.slice(0, 2), move.slice(2, 4))).toBe(true);
      moves.next({ move, castling: false });
      fixture.detectChanges();
    };
    return { fixture, root, position, moves, play, pause, animate, confirm };
  }

  it('handles blocked playback, mutes immediately and resumes on the next live move', async () => {
    const { fixture, root, moves, play, pause } = liveBoard();
    play.mockRejectedValueOnce(new DOMException('Blocked', 'NotAllowedError'));
    const toggle = root.querySelector<HTMLButtonElement>('.sound-toggle')!;
    expect(toggle.getAttribute('aria-pressed')).toBe('true');
    moves.next({ move: 'e2e4', castling: false });
    await fixture.whenStable();
    moves.next({ move: 'e7e5', castling: false });
    expect(play).toHaveBeenCalledTimes(2);

    toggle.click();
    fixture.detectChanges();
    expect(toggle.getAttribute('aria-pressed')).toBe('false');
    expect(pause).toHaveBeenCalledOnce();
    moves.next({ move: 'g1f3', castling: false });
    expect(play).toHaveBeenCalledTimes(2);
    toggle.click();
    expect(play).toHaveBeenCalledTimes(2);
    moves.next({ move: 'b8c6', castling: false });
    expect(play).toHaveBeenCalledTimes(3);
    fixture.destroy();
    expect(moves.observed).toBe(false);
  });

  it('keeps the committed board interactive during motion and clears the overlay on replacement', () => {
    const { fixture, root, position, confirm } = liveBoard();
    fixture.componentRef.setInput('color', 'Black');
    fixture.detectChanges();
    const square = root.querySelector<HTMLButtonElement>('[data-square="e4"]')!;
    const selected = vi.fn();
    fixture.componentInstance.squareSelected.subscribe(selected);
    square.focus();
    confirm('e2e4');
    const moving = root.querySelector<HTMLElement>('.moving-piece')!;
    expect(moving.style.getPropertyValue('--offset')).toBe('translate(0%, -200%)');
    expect(moving.getAttribute('aria-hidden')).toBe('true');
    expect(square.getAttribute('aria-label')).toBe('e4, White pawn');
    expect(document.activeElement).toBe(square);
    square.click();
    expect(selected).toHaveBeenCalledWith('e4');

    position.importFen('7k/8/8/8/8/8/8/7K');
    fixture.detectChanges();
    expect(root.querySelector('.moving-piece, .arriving')).toBeNull();
    expect(square.getAttribute('aria-label')).toBe('e4, empty');
  });

  it('cancels movement immediately and controls sound independently', () => {
    const { fixture, root, animate, confirm, play } = liveBoard();
    confirm('e2e4');
    expect(root.querySelector('.moving-piece')).not.toBeNull();
    animate.click();
    fixture.detectChanges();
    expect(animate.getAttribute('aria-pressed')).toBe('false');
    expect(root.querySelector('.moving-piece, .arriving')).toBeNull();
    confirm('e7e5');
    expect(root.querySelector('.moving-piece')).toBeNull();
    expect(play).toHaveBeenCalledTimes(2);

    root.querySelector<HTMLButtonElement>('.sound-toggle')!.click();
    animate.click();
    fixture.detectChanges();
    expect(root.querySelector('.moving-piece')).toBeNull();
    confirm('h1g1');
    expect(root.querySelector('.moving-piece')).not.toBeNull();
    expect(play).toHaveBeenCalledTimes(2);
  });

  it('honors reduced motion at load and when the system setting changes during a move', () => {
    const preference = Object.assign(new EventTarget(), { matches: true });
    vi.stubGlobal('matchMedia', () => preference);
    const { fixture, root, animate, confirm, play } = liveBoard();
    confirm('e2e4');
    expect(animate.disabled).toBe(true);
    expect(animate.getAttribute('aria-pressed')).toBe('false');
    expect(root.querySelector('.moving-piece')).toBeNull();

    preference.matches = false;
    preference.dispatchEvent(new Event('change'));
    confirm('e7e5');
    expect(animate.disabled).toBe(false);
    expect(root.querySelector('.moving-piece')).not.toBeNull();

    preference.matches = true;
    preference.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    expect(root.querySelector('.moving-piece, .arriving')).toBeNull();
    expect(play).toHaveBeenCalledTimes(2);
  });

  it('renders FEN and square edits through the same cells in both orientations', () => {
    const fixture = TestBed.createComponent(ChessBoard);
    const root: HTMLElement = fixture.nativeElement;
    const squares = () => [...root.querySelectorAll<HTMLElement>('[data-square]')];
    fixture.componentRef.setInput('color', 'White');
    fixture.componentRef.setInput('targets', new Set<string>());
    const position = new BoardPosition();
    position.importFen('r7/8/8/8/8/8/8/7R');
    fixture.componentRef.setInput('position', position);
    fixture.detectChanges();

    expect(squares()).toHaveLength(64);
    const a8 = squares()[0];
    const h1 = squares()[63];
    expect(a8.getAttribute('aria-label')).toBe('a8, Black rook');
    expect(h1.getAttribute('aria-label')).toBe('h1, White rook');
    expect(a8.querySelector('img')?.getAttribute('src')).toBe('chess-pieces/br.svg');
    expect(h1.querySelector('img')?.getAttribute('src')).toBe('chess-pieces/wr.svg');

    expect(position.importFen('invalid')).toBe(false);
    fixture.componentRef.setInput('color', 'Black');
    fixture.detectChanges();
    expect(squares()[0]).toBe(h1);
    expect(squares()[63]).toBe(a8);
    expect(h1.getAttribute('aria-label')).toBe('h1, White rook');
    expect(squares()[0].querySelector('.rank')?.textContent).toBe('1');
    expect(squares()[56].querySelector('.file')?.textContent).toBe('h');

    position.setPiece(63, 'Q');
    fixture.detectChanges();
    expect(squares()[0]).toBe(h1);
    expect(h1.getAttribute('aria-label')).toBe('h1, White queen');
    expect(h1.querySelector('img')?.getAttribute('src')).toBe('chess-pieces/wq.svg');

    position.importFen('8/8/8/8/8/8/8/8');
    fixture.detectChanges();
    expect(h1.getAttribute('aria-label')).toBe('h1, empty');
    expect(h1.querySelector('img')).toBeNull();
  });

  it('renders all twelve local piece images with the square providing the accessible name', () => {
    const fixture = TestBed.createComponent(ChessBoard);
    const root: HTMLElement = fixture.nativeElement;
    fixture.componentRef.setInput('color', 'White');
    fixture.componentRef.setInput('targets', new Set<string>());
    fixture.componentRef.setInput('position', new BoardPosition(() => 'rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR'));
    fixture.detectChanges();

    const images = [...root.querySelectorAll<HTMLImageElement>('img.piece')];
    expect(images).toHaveLength(32);
    expect([...new Set(images.map(image => image.getAttribute('src')))].sort()).toEqual([
      'chess-pieces/bb.svg', 'chess-pieces/bk.svg', 'chess-pieces/bn.svg',
      'chess-pieces/bp.svg', 'chess-pieces/bq.svg', 'chess-pieces/br.svg',
      'chess-pieces/wb.svg', 'chess-pieces/wk.svg', 'chess-pieces/wn.svg',
      'chess-pieces/wp.svg', 'chess-pieces/wq.svg', 'chess-pieces/wr.svg',
    ]);
    expect(images.every(image => image.getAttribute('alt') === '' && !image.draggable)).toBe(true);
  });
});
