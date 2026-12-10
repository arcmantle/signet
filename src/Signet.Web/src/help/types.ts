export interface HelpSection {
  heading: string;
  body: string;
  bullets?: string[];
  code?: string;
}

export interface HelpTopic {
  id: string;
  title: string;
  category: 'Core' | 'Accounts' | 'AI & Search' | 'Automation';
  summary: string;
  sections: HelpSection[];
  related?: string[];
}
