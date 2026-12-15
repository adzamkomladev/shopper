import { useQuery } from "@tanstack/react-query";
import { Button } from "@shopper/ui/components/button";
import { downloadsQuery } from "../../queries/licence/licence";
import { LoadError } from "../register/states";

const files = {
  installer: "Box installer",
  till: "Till installer",
  update: "Update bundle",
  image: "Docker image",
  compose: "compose.yml",
  env: ".env.example",
  init: "init.sh",
};
export function Downloads() {
  const query = useQuery(downloadsQuery());
  if (query.isError)
    return <LoadError error={query.error} what="downloads" onRetry={() => void query.refetch()} />;
  if (!query.data) return <p role="status">Preparing downloads…</p>;
  return (
    <section className="flex flex-col gap-3">
      <h2 className="text-lg font-semibold">Install Shopper</h2>
      <p>
        Use the Box installer or follow the Docker instructions in the{" "}
        <a
          className="text-primary underline"
          href="https://github.com/adzamkomladev/shopper/blob/main/docs/guides/start.md"
        >
          installation guide
        </a>
        .
      </p>
      <div className="flex flex-wrap gap-2">
        {Object.entries(query.data).map(([key, url]) => (
          <Button asChild key={key} variant="outline">
            <a href={url}>{files[key as keyof typeof files]}</a>
          </Button>
        ))}
      </div>
    </section>
  );
}
