export function CitationChip({ index, citation, onOpen }) {
  return (
    <button
      type="button"
      className="nc-citation-chip"
      onClick={() => onOpen?.(citation?.chunkId)}
      title="Open source chunk"
    >
      [{index}]
    </button>
  );
}
