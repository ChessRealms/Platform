import { TestBed } from '@angular/core/testing';
import { Subject } from 'rxjs';
import { vi } from 'vitest';
import { BoardPosition } from './board-position';
import { ChessBoard } from './chess-board';

describe('ChessBoard', () => {
  it('handles blocked playback, mutes immediately and resumes on the next live move', async () => {
    const fixture = TestBed.createComponent(ChessBoard);
    const moves = new Subject<string>();
    fixture.componentRef.setInput('position', new BoardPosition());
    fixture.componentRef.setInput('color', 'White');
    fixture.componentRef.setInput('targets', new Set<string>());
    fixture.componentRef.setInput('liveMoves', moves);
    fixture.detectChanges();
    const root: HTMLElement = fixture.nativeElement;
    const audio = root.querySelector('audio')!;
    const play = vi.spyOn(audio, 'play').mockRejectedValueOnce(new DOMException('Blocked', 'NotAllowedError'))
      .mockResolvedValue(undefined);
    const pause = vi.spyOn(audio, 'pause').mockImplementation(() => {});
    const toggle = root.querySelector<HTMLButtonElement>('.sound-toggle')!;
    expect(toggle.getAttribute('aria-pressed')).toBe('true');
    moves.next('e2e4');
    await fixture.whenStable();
    moves.next('e7e5');
    expect(play).toHaveBeenCalledTimes(2);

    toggle.click();
    fixture.detectChanges();
    expect(toggle.getAttribute('aria-pressed')).toBe('false');
    expect(pause).toHaveBeenCalledOnce();
    moves.next('g1f3');
    expect(play).toHaveBeenCalledTimes(2);
    toggle.click();
    expect(play).toHaveBeenCalledTimes(2);
    moves.next('b8c6');
    expect(play).toHaveBeenCalledTimes(3);
    fixture.destroy();
    expect(moves.observed).toBe(false);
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
