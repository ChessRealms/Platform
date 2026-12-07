import { TestBed } from '@angular/core/testing';
import { ChessBoard } from './chess-board';

describe('ChessBoard', () => {
  it('renders FEN and square edits through the same cells in both orientations', () => {
    const fixture = TestBed.createComponent(ChessBoard);
    const root: HTMLElement = fixture.nativeElement;
    const squares = () => [...root.querySelectorAll<HTMLElement>('[data-square]')];
    fixture.componentRef.setInput('color', 'White');
    fixture.componentRef.setInput('targets', new Set<string>());
    fixture.componentRef.setInput('fen', 'r7/8/8/8/8/8/8/7R');
    fixture.detectChanges();

    expect(squares()).toHaveLength(64);
    const a8 = squares()[0];
    const h1 = squares()[63];
    expect(a8.getAttribute('aria-label')).toBe('a8, Black rook');
    expect(h1.getAttribute('aria-label')).toBe('h1, White rook');

    fixture.componentRef.setInput('fen', 'invalid');
    fixture.componentRef.setInput('color', 'Black');
    fixture.detectChanges();
    expect(squares()[0]).toBe(h1);
    expect(squares()[63]).toBe(a8);
    expect(h1.getAttribute('aria-label')).toBe('h1, White rook');
    expect(squares()[0].querySelector('.rank')?.textContent).toBe('1');
    expect(squares()[56].querySelector('.file')?.textContent).toBe('h');

    fixture.componentInstance.position.setPiece(63, 'Q');
    fixture.detectChanges();
    expect(squares()[0]).toBe(h1);
    expect(h1.getAttribute('aria-label')).toBe('h1, White queen');

    fixture.componentRef.setInput('fen', '8/8/8/8/8/8/8/8');
    fixture.detectChanges();
    expect(h1.getAttribute('aria-label')).toBe('h1, empty');
  });
});
