/** Whether two frequencies in MHz are the same channel. */
exports.sameFrequency = (a, b) => Math.abs(a - b) < 0.00005;
