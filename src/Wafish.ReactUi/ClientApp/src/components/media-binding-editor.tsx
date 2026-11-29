import { useApi } from "@/hooks/api";
import { Field, parseObject, QueryState } from "@/components/workspace";

export function MediaBindingEditor({
  value,
  onChange,
}: {
  value: string;
  onChange: (value: string) => void;
}) {
  const names = useApi("api/media-sources/local/names");
  let binding;
  try {
    binding = parseObject(value);
  } catch {
    return <p role="alert">Invalid JSON</p>;
  }
  const source = String(binding.source ?? "");
  const delivery = String(binding.delivery ?? "stream");
  const options = Array.isArray(names.data) ? (names.data as string[]) : [];
  return (
    <QueryState query={names}>
      <Field label="Source">
        <select
          aria-label="Source"
          className="native-select"
          value={source}
          onChange={(e) =>
            onChange(JSON.stringify({ source: e.target.value, delivery }))
          }
        >
          <option value="">Select source</option>
          {source && !options.includes(source) && (
            <option value={source}>{source} (unavailable)</option>
          )}
          {options.map((name) => (
            <option key={name}>{name}</option>
          ))}
        </select>
      </Field>
      <Field label="Delivery">
        <select
          aria-label="Delivery"
          className="native-select"
          value={delivery}
          onChange={(e) =>
            onChange(JSON.stringify({ source, delivery: e.target.value }))
          }
        >
          <option value="stream">Stream through Wafish</option>
          <option value="redirect">Signed redirect</option>
        </select>
      </Field>
      {delivery === "redirect" && (
        <p>
          Anyone holding the link can use it until expiry, including after
          logout.
        </p>
      )}
    </QueryState>
  );
}
