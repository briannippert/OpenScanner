import '@testing-library/jest-dom';
import { configure } from '@testing-library/react';

// findBy*/waitFor give up after 1s by default, which a loaded machine (or a coverage run)
// can exceed while a lazy dialog loads. Waiting longer only costs time when a test fails.
configure({ asyncUtilTimeout: 5000 });

// jsdom has no canvas: getContext() returns null after printing "Not implemented" for every
// meter and spectrogram a test renders. The components already handle a null context, so
// return it quietly.
HTMLCanvasElement.prototype.getContext = (() => null) as typeof HTMLCanvasElement.prototype.getContext;
