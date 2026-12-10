import type { HelpTopic } from './types';

interface HelpModule {
  default?: HelpTopic;
  help?: HelpTopic;
}

// Auto-discover every *.help.ts file in this directory — zero manual wiring needed.
const modules = import.meta.glob<HelpModule>('./*.help.ts', { eager: true });

const topicsList: HelpTopic[] = [];
const topicsById = new Map<string, HelpTopic>();

for (const mod of Object.values(modules)) {
  const topic = mod.help ?? mod.default;
  if (topic && topic.id) {
    topicsList.push(topic);
    topicsById.set(topic.id, topic);
  }
}

topicsList.sort((a, b) => a.category.localeCompare(b.category) || a.title.localeCompare(b.title));

export function getAllHelpTopics(): HelpTopic[] {
  return topicsList;
}

export function getHelpTopic(id: string): HelpTopic | undefined {
  return topicsById.get(id);
}

export function openHelpTopic(topicId?: string) {
  window.dispatchEvent(
    new CustomEvent<{ topicId?: string }>('signet:open-help', {
      detail: { topicId },
    })
  );
}
