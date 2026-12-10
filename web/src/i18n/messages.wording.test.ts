import { en, et } from './messages';

// docs/specs/explain-palette-et.md E15 and E20 (#241, #242): texts the QA walk found odd or developer-worded.

describe('explain-palette-et wording', () => {
  it('E20: Estonian texts read naturally', () => {
    expect(et['home.empty']).toBe('Sind ei oota praegu midagi.');
    expect(et['preview.notDrawn']).toBe('eelvaade; number võetakse kinnitamisel');
    expect(et['explain.notFound']).toBe('Selgitust ei leitud: sellist kirjet pole.');
  });

  it('E15: a line without facts is described in plain words, not as what a module stated', () => {
    expect(en['explain.noFacts']).toBe('No further details for this line.');
    expect(et['explain.noFacts']).toBe('Selle rea kohta rohkem üksikasju pole.');
  });
});
